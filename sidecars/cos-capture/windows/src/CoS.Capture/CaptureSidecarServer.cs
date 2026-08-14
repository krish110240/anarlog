using System.Text.Json;

namespace CoS.Capture;

/// <summary>
/// Versioned JSON-lines control protocol used by the Anarlog desktop sidecar.
/// Protocol messages are written to stdout; diagnostics belong on stderr.
/// </summary>
public sealed class CaptureSidecarServer(
    TextReader input,
    TextWriter output,
    TextWriter? diagnostics = null,
    Func<string, CaptureMode, uint?, IAudioSource>? sourceFactory = null)
{
    public const int ProtocolVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly TextWriter diagnostics = diagnostics ?? TextWriter.Null;
    private readonly Func<string, CaptureMode, uint?, IAudioSource> sourceFactory =
        sourceFactory ?? CreateSource;
    private CaptureSession? session;
    private IReadOnlyList<IAudioSource> sources = [];
    private string? lastSessionDirectory;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        await WriteAsync(new
        {
            @event = "ready",
            data = new { protocolVersion = ProtocolVersion, product = "CoS.Capture" },
        }).ConfigureAwait(false);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                var shouldShutdown = await HandleLineAsync(line, cancellationToken).ConfigureAwait(false);
                if (shouldShutdown) break;
            }
        }
        finally
        {
            await DisposeSessionAsync().ConfigureAwait(false);
        }
    }

    private async Task<bool> HandleLineAsync(string line, CancellationToken cancellationToken)
    {
        string? id = null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            id = RequiredString(root, "id");
            var method = RequiredString(root, "method").ToLowerInvariant();
            var parameters = root.TryGetProperty("params", out var value) ? value : default;

            var result = method switch
            {
                "hello" => Hello(),
                "start" => await StartAsync(parameters, cancellationToken).ConfigureAwait(false),
                "pause" => Pause(),
                "resume" => Resume(),
                "status" => Status(),
                "stop" => await StopAsync(cancellationToken).ConfigureAwait(false),
                "shutdown" => await StopAsync(cancellationToken).ConfigureAwait(false),
                _ => throw new ProtocolException("method_not_found", $"Unknown method '{method}'."),
            };

            await WriteAsync(new { id, ok = true, result }).ConfigureAwait(false);
            return method == "shutdown";
        }
        catch (Exception error)
        {
            var protocolError = error as ProtocolException;
            await diagnostics.WriteLineAsync(error.ToString()).ConfigureAwait(false);
            await diagnostics.FlushAsync().ConfigureAwait(false);
            await WriteAsync(new
            {
                id,
                ok = false,
                error = new
                {
                    code = protocolError?.Code ?? "internal_error",
                    message = error.Message,
                },
            }).ConfigureAwait(false);
            return false;
        }
    }

    private static object Hello() => new
    {
        protocolVersion = ProtocolVersion,
        capabilities = new[] { "call", "meeting", "mic", "system", "process", "pause" },
    };

    private async Task<object> StartAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        if (session is not null)
            throw new ProtocolException("already_recording", "A capture session is already active.");

        var recordingsRoot = OptionalString(parameters, "recordingsRoot")
            ?? Path.Combine(Environment.CurrentDirectory, "recordings");
        recordingsRoot = Path.GetFullPath(recordingsRoot);
        var modeName = OptionalString(parameters, "mode")?.ToLowerInvariant() ?? "call";
        var mode = modeName switch
        {
            "call" => CaptureMode.Call,
            "meeting" => CaptureMode.Meeting,
            _ => throw new ProtocolException("invalid_params", "mode must be 'call' or 'meeting'."),
        };
        var sourceName = OptionalString(parameters, "source")?.ToLowerInvariant() ?? "mic";
        uint? processId = null;
        if (parameters.ValueKind == JsonValueKind.Object &&
            parameters.TryGetProperty("processId", out var processIdElement) &&
            processIdElement.TryGetUInt32(out var parsedProcessId))
            processId = parsedProcessId;
        if (sourceName == "process" && processId is null)
            throw new ProtocolException("invalid_params", "source 'process' requires processId.");

        var source = sourceFactory(sourceName, mode, processId);
        var nextSession = new CaptureSession(recordingsRoot, [source]);
        try
        {
            CrashRecovery.Recover(recordingsRoot);
            await nextSession.ArmAsync(cancellationToken).ConfigureAwait(false);
            await nextSession.StartRecordingAsync(cancellationToken).ConfigureAwait(false);
            session = nextSession;
            sources = [source];
            lastSessionDirectory = nextSession.SessionDirectory;
            return SessionSnapshot();
        }
        catch
        {
            await nextSession.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private object Pause()
    {
        RequireSession().Pause();
        return SessionSnapshot();
    }

    private object Resume()
    {
        RequireSession().Resume();
        return SessionSnapshot();
    }

    private object Status() => session is null
        ? new { state = "idle", sessionDirectory = lastSessionDirectory }
        : SessionSnapshot();

    private async Task<object> StopAsync(CancellationToken cancellationToken)
    {
        if (session is null)
            return new { state = "idle", sessionDirectory = lastSessionDirectory };

        var directory = session.SessionDirectory;
        await session.StopAsync(cancellationToken).ConfigureAwait(false);
        await DisposeSessionAsync().ConfigureAwait(false);
        lastSessionDirectory = directory;
        return new { state = "stopped", sessionDirectory = directory };
    }

    private object SessionSnapshot()
    {
        var current = RequireSession();
        return new
        {
            state = current.State.ToString().ToLowerInvariant(),
            sessionId = current.SessionId,
            sessionDirectory = current.SessionDirectory,
            streams = sources.SelectMany(source => source.Streams).Select(stream => new
            {
                id = stream.Id,
                sampleRate = stream.Format.SampleRate,
                channels = stream.Format.Channels,
                bitsPerSample = stream.Format.BitsPerSample,
            }),
            dropouts = sources.Sum(source => source.DropoutCount),
        };
    }

    private CaptureSession RequireSession() => session
        ?? throw new ProtocolException("not_recording", "No capture session is active.");

    private async Task DisposeSessionAsync()
    {
        if (session is not null)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            session = null;
            sources = [];
        }
    }

    private async Task WriteAsync(object message)
    {
        await output.WriteLineAsync(JsonSerializer.Serialize(message, JsonOptions)).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
    }

    private static string RequiredString(JsonElement element, string property)
    {
        var value = OptionalString(element, property);
        return string.IsNullOrWhiteSpace(value)
            ? throw new ProtocolException("invalid_request", $"'{property}' is required.")
            : value;
    }

    private static string? OptionalString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static IAudioSource CreateSource(string source, CaptureMode mode, uint? processId) => source switch
    {
        "mic" => new MicrophoneSource(mode),
        "system" => new SystemLoopbackSource(),
        "process" when processId is not null => new ProcessLoopbackSource(processId.Value),
        _ => throw new ProtocolException("invalid_params", "source must be 'mic', 'system', or 'process'."),
    };

    private sealed class ProtocolException(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }
}
