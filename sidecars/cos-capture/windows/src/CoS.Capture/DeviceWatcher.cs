using NAudio.CoreAudioApi;

namespace CoS.Capture;

public sealed record AudioDeviceChange(string Kind, string? PreviousId, string? CurrentId, DateTimeOffset At);

/// <summary>Polls the two default endpoints without doing work on a WASAPI callback thread.</summary>
public sealed class DeviceWatcher : IAsyncDisposable
{
    private readonly TimeSpan interval;
    private CancellationTokenSource? cancellation;
    private Task? worker;

    public DeviceWatcher(TimeSpan? interval = null) => this.interval = interval ?? TimeSpan.FromSeconds(1);

    public event Action<AudioDeviceChange>? Changed;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (worker is not null) return Task.CompletedTask;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        worker = Task.Run(() => WatchAsync(cancellation.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        var previousCapture = GetDefaultId(DataFlow.Capture);
        var previousRender = GetDefaultId(DataFlow.Render);
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            var capture = GetDefaultId(DataFlow.Capture);
            var render = GetDefaultId(DataFlow.Render);
            if (!StringComparer.Ordinal.Equals(capture, previousCapture))
            {
                Publish(new("default-capture", previousCapture, capture, DateTimeOffset.UtcNow));
                previousCapture = capture;
            }
            if (!StringComparer.Ordinal.Equals(render, previousRender))
            {
                Publish(new("default-render", previousRender, render, DateTimeOffset.UtcNow));
                previousRender = render;
            }
        }
    }

    private static string? GetDefaultId(DataFlow flow)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(flow, Role.Communications);
            return device.ID;
        }
        catch { return null; }
    }

    private void Publish(AudioDeviceChange change)
    {
        try { Changed?.Invoke(change); }
        catch { /* A device notification must never take down capture. */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (cancellation is null) return;
        cancellation.Cancel();
        if (worker is not null)
        {
            try { await worker.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        cancellation.Dispose();
    }
}
