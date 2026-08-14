using System.Text.Json;

namespace CoS.Capture;

public sealed record RecoveryResult(int ManifestsRecovered, int TemporaryFilesRemoved);

public static class CrashRecovery
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static RecoveryResult Recover(string root)
    {
        if (!Directory.Exists(root)) return new(0, 0);
        var recovered = 0;
        var removed = 0;
        foreach (var temporary in Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories))
        {
            File.Delete(temporary);
            removed++;
        }
        foreach (var path in Directory.EnumerateFiles(root, "session.json", SearchOption.AllDirectories))
        {
            var manifest = JsonSerializer.Deserialize<SessionManifest>(File.ReadAllBytes(path), JsonOptions);
            if (manifest is null || manifest.EndedAt is not null) continue;
            manifest.Recovered = true;
            manifest.EndedAt = DateTimeOffset.UtcNow;
            var temporary = path + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, manifest, JsonOptions);
                stream.Flush(true);
            }
            File.Move(temporary, path, true);
            recovered++;
        }
        return new(recovered, removed);
    }
}
