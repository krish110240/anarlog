using System.Runtime.InteropServices;
using CoS.Capture.Interop;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CoS.Capture;

public sealed class MicrophoneSource(CaptureMode mode) : AudioSourceBase
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly CaptureMode mode = mode;
    private CancellationTokenSource? runCancellation;
    private Task? captureTask;
    private MMDeviceEnumerator? enumerator;
    private MMDevice? device;
    private AudioClient? audioClient;
    private AudioCaptureClient? captureClient;
    private Pcm16Converter? converter48;
    private Pcm16Converter? converter16;
    private long sample48;
    private long sample16;

    private static readonly PcmFormat Format48 = new(48_000);
    private static readonly PcmFormat Format16 = new(16_000);
    private static readonly IReadOnlyList<AudioStreamDescriptor> CallStreams =
    [new("mic-48k", Format48), new("mic-16k", Format16)];
    private static readonly IReadOnlyList<AudioStreamDescriptor> MeetingStreams =
    [new("mic", Format16)];

    public override string Name => "Default RAW microphone";
    public override IReadOnlyList<AudioStreamDescriptor> Streams => mode == CaptureMode.Call ? CallStreams : MeetingStreams;

    public override async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (captureTask is not null) return;
            enumerator = new MMDeviceEnumerator();
            device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            audioClient = WasapiRawClientFactory.Create(device);
            var nativeFormat = audioClient.MixFormat;
            audioClient.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, 1_000_000, 0, nativeFormat, Guid.Empty);
            captureClient = audioClient.AudioCaptureClient;
            converter48 = mode == CaptureMode.Call ? new Pcm16Converter(nativeFormat, 48_000) : null;
            converter16 = new Pcm16Converter(nativeFormat, 16_000);
            runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            audioClient.Start();
            captureTask = Task.Run(() => CaptureLoopAsync(nativeFormat, runCancellation.Token), CancellationToken.None);
        }
        finally
        {
            lifecycle.Release();
        }
    }

    private async Task CaptureLoopAsync(WaveFormat nativeFormat, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                while (captureClient!.GetNextPacketSize() > 0)
                {
                    var pointer = captureClient.GetBuffer(out var frames, out var flags);
                    try
                    {
                        var bytes = frames * nativeFormat.BlockAlign;
                        var raw = new byte[bytes];
                        if (!flags.HasFlag(AudioClientBufferFlags.Silent)) Marshal.Copy(pointer, raw, 0, bytes);
                        var now = DateTimeOffset.UtcNow;
                        if (converter48 is not null)
                        {
                            var pcm48 = converter48.Convert(raw, frames, nativeFormat.SampleRate, 48_000);
                            Publish(new AudioBlock("mic-48k", Format48, pcm48, sample48, now));
                            sample48 += pcm48.Length / Format48.BlockAlign;
                        }
                        var pcm16 = converter16!.Convert(raw, frames, nativeFormat.SampleRate, 16_000);
                        var id = mode == CaptureMode.Call ? "mic-16k" : "mic";
                        Publish(new AudioBlock(id, Format16, pcm16, sample16, now));
                        sample16 += pcm16.Length / Format16.BlockAlign;
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(frames);
                    }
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
            audioClient?.Stop();
            captureTask = null;
            runCancellation.Dispose();
            runCancellation = null;
            captureClient?.Dispose();
            audioClient?.Dispose();
            device?.Dispose();
            enumerator?.Dispose();
            captureClient = null;
            audioClient = null;
            device = null;
            enumerator = null;
        }
        finally
        {
            lifecycle.Release();
        }
    }
}
