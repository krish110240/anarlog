namespace CoS.Capture;

public enum CaptureSessionState { Created, Armed, Recording, Paused, Stopped }

public sealed class CaptureSession : IAsyncDisposable
{
    private readonly IReadOnlyList<IAudioSource> sources;
    private readonly DeviceWatcher watcher;
    private readonly bool ownsWatcher;
    private readonly Dictionary<string, PcmRingBuffer> rings = [];
    private readonly Dictionary<string, object> streamGates = [];
    private readonly Dictionary<string, ChunkWriter> writers = [];
    private readonly List<Task> readers = [];
    private readonly SemaphoreSlim transition = new(1, 1);
    private CancellationTokenSource? lifetime;

    public CaptureSession(string recordingsRoot, IEnumerable<IAudioSource> sources, DeviceWatcher? watcher = null,
        TimeSpan? preRoll = null, TimeSpan? chunkDuration = null, string? sessionId = null)
    {
        this.sources = sources.ToArray();
        if (this.sources.Count == 0) throw new ArgumentException("At least one audio source is required.", nameof(sources));
        this.watcher = watcher ?? new DeviceWatcher();
        ownsWatcher = watcher is null;
        SessionId = sessionId ?? DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        SessionDirectory = Path.Combine(recordingsRoot, SessionId);
        PreRoll = preRoll ?? TimeSpan.FromSeconds(60);
        ChunkDuration = chunkDuration ?? TimeSpan.FromSeconds(10);
        foreach (var stream in this.sources.SelectMany(source => source.Streams))
        {
            if (!rings.TryAdd(stream.Id, new PcmRingBuffer(stream.Format, PreRoll)))
                throw new ArgumentException($"Duplicate stream id '{stream.Id}'.", nameof(sources));
            streamGates.Add(stream.Id, new object());
        }
    }

    public string SessionId { get; }
    public string SessionDirectory { get; }
    public TimeSpan PreRoll { get; }
    public TimeSpan ChunkDuration { get; }
    public CaptureSessionState State { get; private set; }

    public async Task ArmAsync(CancellationToken cancellationToken = default)
    {
        await transition.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State != CaptureSessionState.Created) throw new InvalidOperationException($"Cannot arm from {State}.");
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            foreach (var source in sources)
            {
                readers.Add(Task.Run(() => ReadSourceAsync(source, lifetime.Token), CancellationToken.None));
                await source.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            watcher.Changed += OnDeviceChanged;
            await watcher.StartAsync(lifetime.Token).ConfigureAwait(false);
            State = CaptureSessionState.Armed;
        }
        finally { transition.Release(); }
    }

    public async Task StartRecordingAsync(CancellationToken cancellationToken = default)
    {
        await transition.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State is not (CaptureSessionState.Armed or CaptureSessionState.Paused))
                throw new InvalidOperationException($"Cannot start recording from {State}.");
            Directory.CreateDirectory(SessionDirectory);
            if (writers.Count == 0)
            {
                var acquired = streamGates.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value).ToArray();
                foreach (var gate in acquired) Monitor.Enter(gate);
                try
                {
                foreach (var source in sources)
                foreach (var stream in source.Streams)
                {
                    var writer = new ChunkWriter(SessionDirectory, SessionId, stream.Id, stream.Format, ChunkDuration);
                    writers.Add(stream.Id, writer);
                    writer.Write(rings[stream.Id].Flush());
                }
                    State = CaptureSessionState.Recording;
                }
                finally
                {
                    foreach (var gate in acquired.Reverse()) Monitor.Exit(gate);
                }
            }
            else State = CaptureSessionState.Recording;
        }
        finally { transition.Release(); }
    }

    public void Pause()
    {
        if (State != CaptureSessionState.Recording) throw new InvalidOperationException($"Cannot pause from {State}.");
        State = CaptureSessionState.Paused;
    }

    public void Resume()
    {
        if (State != CaptureSessionState.Paused) throw new InvalidOperationException($"Cannot resume from {State}.");
        State = CaptureSessionState.Recording;
    }

    private async Task ReadSourceAsync(IAudioSource source, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var block in source.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                lock (streamGates[block.StreamId])
                {
                    rings[block.StreamId].Write(block.Pcm);
                    if (State == CaptureSessionState.Recording && writers.TryGetValue(block.StreamId, out var writer))
                        writer.Write(block.Pcm);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void OnDeviceChanged(AudioDeviceChange change) => _ = RecoverSourcesAsync(change);

    private async Task RecoverSourcesAsync(AudioDeviceChange change)
    {
        var reason = $"{change.Kind}: {change.PreviousId ?? "<none>"} -> {change.CurrentId ?? "<none>"}";
        foreach (var pair in writers)
            lock (streamGates[pair.Key]) pair.Value.RecordDiscontinuity(reason);
        foreach (var source in sources) await source.ReopenAsync(lifetime?.Token ?? default).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await transition.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State == CaptureSessionState.Stopped) return;
            watcher.Changed -= OnDeviceChanged;
            lifetime?.Cancel();
            foreach (var source in sources) await source.StopAsync(cancellationToken).ConfigureAwait(false);
            try { await Task.WhenAll(readers).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            foreach (var writer in writers.Values) writer.Complete();
            State = CaptureSessionState.Stopped;
        }
        finally { transition.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        foreach (var writer in writers.Values) await writer.DisposeAsync().ConfigureAwait(false);
        foreach (var source in sources) await source.DisposeAsync().ConfigureAwait(false);
        if (ownsWatcher) await watcher.DisposeAsync().ConfigureAwait(false);
        lifetime?.Dispose();
        transition.Dispose();
    }
}
