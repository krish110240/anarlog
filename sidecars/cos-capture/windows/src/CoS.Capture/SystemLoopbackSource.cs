using System.Threading.Channels;
using NAudio.Wave;

namespace CoS.Capture;

public sealed class SystemLoopbackSource : AudioSourceBase
{
    private static readonly PcmFormat OutputFormat = new(16_000);
    private static readonly IReadOnlyList<AudioStreamDescriptor> OutputStreams = [new("system", OutputFormat)];
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private WasapiLoopbackCapture? capture;
    private Channel<byte[]>? raw;
    private CancellationTokenSource? runCancellation;
    private Task? worker;
    private Pcm16Converter? converter;
    private long samples;

    public override string Name => "System loopback";
    public override IReadOnlyList<AudioStreamDescriptor> Streams => OutputStreams;

    public override async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (capture is not null) return;
            capture = new WasapiLoopbackCapture();
            converter = new Pcm16Converter(capture.WaveFormat, 16_000);
            raw = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            worker = Task.Run(() => ConvertLoopAsync(capture.WaveFormat, runCancellation.Token), CancellationToken.None);
            capture.StartRecording();
        }
        finally { lifecycle.Release(); }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs args)
    {
        var copy = args.Buffer.AsSpan(0, args.BytesRecorded).ToArray();
        if (!raw!.Writer.TryWrite(copy)) IncrementDropout();
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args)
    {
        if (args.Exception is not null) IncrementDropout();
    }

    private async Task ConvertLoopAsync(WaveFormat nativeFormat, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var block in raw!.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                var frames = block.Length / nativeFormat.BlockAlign;
                var pcm = converter!.Convert(block, frames, nativeFormat.SampleRate, 16_000);
                Publish(new AudioBlock("system", OutputFormat, pcm, samples, DateTimeOffset.UtcNow));
                samples += pcm.Length / OutputFormat.BlockAlign;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (capture is null) return;
            capture.StopRecording();
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            raw!.Writer.TryComplete();
            runCancellation!.Cancel();
            if (worker is not null) try { await worker.ConfigureAwait(false); } catch (OperationCanceledException) { }
            capture.Dispose();
            runCancellation.Dispose();
            capture = null;
            raw = null;
            runCancellation = null;
            worker = null;
        }
        finally { lifecycle.Release(); }
    }
}
