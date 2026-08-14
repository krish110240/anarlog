namespace CoS.Capture;

public enum CaptureMode
{
    Call,
    Meeting,
}

public sealed record PcmFormat(int SampleRate, short BitsPerSample = 16, short Channels = 1)
{
    public int BlockAlign => Channels * BitsPerSample / 8;
    public int BytesPerSecond => SampleRate * BlockAlign;
}

public sealed record AudioStreamDescriptor(string Id, PcmFormat Format);

public sealed record AudioBlock(
    string StreamId,
    PcmFormat Format,
    byte[] Pcm,
    long StartSample,
    DateTimeOffset CapturedAt);

public interface IAudioSource : IAsyncDisposable
{
    string Name { get; }
    IReadOnlyList<AudioStreamDescriptor> Streams { get; }
    long DropoutCount { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
    Task ReopenAsync(CancellationToken cancellationToken = default);
    IAsyncEnumerable<AudioBlock> ReadAllAsync(CancellationToken cancellationToken = default);
}
