using System.Runtime.InteropServices;
using CoS.Capture.Interop;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CoS.Capture;

public sealed class ProcessLoopbackSource(uint processId) : AudioSourceBase
{
    private static readonly PcmFormat OutputFormat = new(16_000);
    private static readonly IReadOnlyList<AudioStreamDescriptor> OutputStreams = [new("process", OutputFormat)];
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly uint processId = processId == Environment.ProcessId
        ? throw new ArgumentException("The recorder's own PID is always excluded.", nameof(processId))
        : processId;
    private ProcessLoopbackClient? client;
    private CancellationTokenSource? runCancellation;
    private Task? captureTask;
    private Pcm16Converter? converter;
    private long samples;

    public override string Name => $"Process loopback PID {processId}";
    public override IReadOnlyList<AudioStreamDescriptor> Streams => OutputStreams;

    public override async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (captureTask is not null) return;
            client = await ProcessLoopbackActivator.ActivateAsync(processId, cancellationToken).ConfigureAwait(false);
            var nativeFormat = client.Initialize();
            converter = new Pcm16Converter(nativeFormat, 16_000);
            runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            client.Start();
            captureTask = Task.Run(() => CaptureLoopAsync(nativeFormat, runCancellation.Token), CancellationToken.None);
        }
        finally { lifecycle.Release(); }
    }

    private async Task CaptureLoopAsync(WaveFormat nativeFormat, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                while (client!.NextPacketSize() > 0)
                {
                    var pointer = client.GetBuffer(out var frames, out var flags);
                    try
                    {
                        var bytes = frames * nativeFormat.BlockAlign;
                        var raw = new byte[bytes];
                        if (!flags.HasFlag(AudioClientBufferFlags.Silent)) Marshal.Copy(pointer, raw, 0, bytes);
                        var pcm = converter!.Convert(raw, frames, nativeFormat.SampleRate, 16_000);
                        Publish(new AudioBlock("process", OutputFormat, pcm, samples, DateTimeOffset.UtcNow));
                        samples += pcm.Length / OutputFormat.BlockAlign;
                    }
                    finally { client.ReleaseBuffer(frames); }
                }
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (captureTask is null) return;
            runCancellation!.Cancel();
            try { await captureTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
            client?.Stop();
            client?.Dispose();
            runCancellation.Dispose();
            client = null;
            runCancellation = null;
            captureTask = null;
        }
        finally { lifecycle.Release(); }
    }
}
