using System.Diagnostics;
using System.Text.Json;
using CoS.Capture;

if (args.Contains("--serve", StringComparer.OrdinalIgnoreCase))
{
    var server = new CaptureSidecarServer(Console.In, Console.Out, Console.Error);
    await server.RunAsync();
    return 0;
}

if (args.Contains("--recover-only", StringComparer.OrdinalIgnoreCase))
{
    var recoveryRoot = Path.GetFullPath(Value("--output") ?? Path.Combine(Environment.CurrentDirectory, "recordings"));
    var recovery = CrashRecovery.Recover(recoveryRoot);
    Console.WriteLine($"Recovery: manifests={recovery.ManifestsRecovered}, temporary-files={recovery.TemporaryFilesRemoved}");
    return 0;
}

if (!args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
{
    Console.WriteLine("CoS.Capture.Cli --selftest [--seconds 60] [--source mic|system|process] [--pid N] [--mode call|meeting] [--output PATH]");
    Console.WriteLine("CoS.Capture.Cli --recover-only [--output PATH]");
    Console.WriteLine("CoS.Capture.Cli --serve  # versioned JSON-lines sidecar protocol on stdin/stdout");
    return 2;
}

var seconds = double.Parse(Value("--seconds") ?? "60", System.Globalization.CultureInfo.InvariantCulture);
var sourceName = (Value("--source") ?? "mic").ToLowerInvariant();
var mode = StringComparer.OrdinalIgnoreCase.Equals(Value("--mode"), "meeting") ? CaptureMode.Meeting : CaptureMode.Call;
var output = Path.GetFullPath(Value("--output") ?? Path.Combine(Environment.CurrentDirectory, "recordings", "p1-selftest"));
IAudioSource source = sourceName switch
{
    "mic" => new MicrophoneSource(mode),
    "system" => new SystemLoopbackSource(),
    "process" when uint.TryParse(Value("--pid"), out var pid) => new ProcessLoopbackSource(pid),
    "process" => throw new ArgumentException("--source process requires --pid N."),
    _ => throw new ArgumentException("--source must be mic, system, or process."),
};

var recovered = CrashRecovery.Recover(output);
Console.WriteLine($"Recovery: manifests={recovered.ManifestsRecovered}, temporary-files={recovered.TemporaryFilesRemoved}");
Console.WriteLine($"Source: {source.Name}");
Console.WriteLine($"Recording for {seconds:F1} seconds to {output}");
var process = Process.GetCurrentProcess();
var cpuStart = process.TotalProcessorTime;
var wall = Stopwatch.StartNew();
await using var session = new CaptureSession(output, [source]);
await session.ArmAsync();
await session.StartRecordingAsync();
await Task.Delay(TimeSpan.FromSeconds(seconds));
await session.StopAsync();
wall.Stop();
process.Refresh();
var cpu = (process.TotalProcessorTime - cpuStart).TotalSeconds / wall.Elapsed.TotalSeconds / Environment.ProcessorCount * 100;

Console.WriteLine($"Session: {session.SessionDirectory}");
Console.WriteLine($"Dropouts: {source.DropoutCount}");
Console.WriteLine($"CPU (normalized): {cpu:F2}%");
var integrity = true;
foreach (var stream in source.Streams)
{
    var directory = Path.Combine(session.SessionDirectory, stream.Id);
    var manifest = JsonSerializer.Deserialize<SessionManifest>(File.ReadAllText(Path.Combine(directory, "session.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    var expectedStart = 0L;
    foreach (var chunk in manifest.Chunks)
    {
        integrity &= chunk.StartSample == expectedStart && File.Exists(Path.Combine(directory, chunk.File));
        expectedStart += chunk.SampleCount;
    }
    var pcm = manifest.Chunks.SelectMany(chunk => ReadPcm16(Path.Combine(directory, chunk.File))).ToArray();
    var rms = pcm.Length == 0 ? 0 : Math.Sqrt(pcm.Average(sample => (double)sample * sample)) / 32768d;
    var peak = pcm.Length == 0 ? 0 : pcm.Max(sample => Math.Abs((int)sample)) / 32768d;
    Console.WriteLine($"{stream.Id}: chunks={manifest.Chunks.Count}, samples={pcm.Length}, RMS={rms:F6}, peak={peak:F6}");
    if (stream.Format.SampleRate >= 16000 && pcm.Length >= 256)
    {
        var classification = new BandClassifier().Classify(pcm, stream.Format.SampleRate);
        Console.WriteLine($"{stream.Id}: band={classification.Label.ToString().ToUpperInvariant()}, ratio={classification.HighBandRatio:F6}, confidence={classification.Confidence:F3}, review={classification.RequiresReview}");
    }
}
Console.WriteLine($"Integrity: {(integrity ? "PASS" : "FAIL")}");
return integrity && source.DropoutCount == 0 ? 0 : 1;

string? Value(string name)
{
    var index = Array.FindIndex(args, item => StringComparer.OrdinalIgnoreCase.Equals(item, name));
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static IEnumerable<short> ReadPcm16(string path)
{
    using var stream = File.OpenRead(path);
    using var reader = new BinaryReader(stream);
    if (new string(reader.ReadChars(4)) != "RIFF") yield break;
    stream.Position = 36;
    if (new string(reader.ReadChars(4)) != "data") yield break;
    var bytes = reader.ReadInt32();
    for (var i = 0; i < bytes / 2; i++) yield return reader.ReadInt16();
}
