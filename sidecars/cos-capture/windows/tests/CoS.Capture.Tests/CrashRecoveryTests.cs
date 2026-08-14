using System.Text.Json;
using CoS.Capture;

namespace CoS.Capture.Tests;

public sealed class CrashRecoveryTests
{
    [Fact]
    public void ClosesOpenManifestAndRemovesUncommittedFiles()
    {
        var root = TestDirectory.Create();
        _ = new ChunkWriter(root, "crashed", "far", new PcmFormat(16000));
        File.WriteAllText(Path.Combine(root, "far", "chunk-00000.wav.tmp"), "partial");

        var result = CrashRecovery.Recover(root);

        var manifest = JsonSerializer.Deserialize<SessionManifest>(File.ReadAllText(Path.Combine(root, "far", "session.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(1, result.ManifestsRecovered);
        Assert.Equal(1, result.TemporaryFilesRemoved);
        Assert.True(manifest!.Recovered);
        Assert.NotNull(manifest.EndedAt);
    }
}
