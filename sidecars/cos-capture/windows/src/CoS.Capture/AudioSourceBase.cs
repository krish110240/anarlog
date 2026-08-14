using System.Threading.Channels;

namespace CoS.Capture;

public abstract class AudioSourceBase : IAudioSource
{
    private readonly Channel<AudioBlock> output = Channel.CreateUnbounded<AudioBlock>(new UnboundedChannelOptions
    {
        SingleReader = false,
        SingleWriter = false,
        AllowSynchronousContinuations = false,
    });
    private int disposed;
    private long dropoutCount;

    public abstract string Name { get; }
    public abstract IReadOnlyList<AudioStreamDescriptor> Streams { get; }
    public long DropoutCount => Volatile.Read(ref dropoutCount);

    protected bool Publish(AudioBlock block) => output.Writer.TryWrite(block);
    protected void IncrementDropout() => Interlocked.Increment(ref dropoutCount);

    public IAsyncEnumerable<AudioBlock> ReadAllAsync(CancellationToken cancellationToken = default) =>
        output.Reader.ReadAllAsync(cancellationToken);

    public abstract Task StartAsync(CancellationToken cancellationToken = default);
    public abstract Task StopAsync(CancellationToken cancellationToken = default);

    public virtual async Task ReopenAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await StopAsync(cancellationToken).ConfigureAwait(false);
            await StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            IncrementDropout();
        }
    }

    protected virtual ValueTask DisposeCoreAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await StopAsync().ConfigureAwait(false);
        output.Writer.TryComplete();
        await DisposeCoreAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
