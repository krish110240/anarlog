using System.Text.Json;
using CoS.Capture;

namespace CoS.Capture.Tests;

public sealed class ChunkWriterTests
{
    [Fact]
    public async Task WritesAtomicContinuousChunksAndFinalPartialChunk()
    {
        var root = TestDirectory.Create();
        var format = new PcmFormat(1000);
        await using (var writer = new ChunkWriter(root, "s1", "mic", format, TimeSpan.FromMilliseconds(100)))
            writer.Write(new byte[format.BlockAlign * 250]);

        var manifest = JsonSerializer.Deserialize<SessionManifest>(
            File.ReadAllText(Path.Combine(root, "mic", "session.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(manifest);
        Assert.Equal(3, manifest.Chunks.Count);
        Assert.Equal(new long[] { 0, 100, 200 }, manifest.Chunks.Select(c => c.StartSample));
        Assert.Equal(new long[] { 100, 100, 50 }, manifest.Chunks.Select(c => c.SampleCount));
        Assert.Empty(Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories));
        Assert.All(manifest.Chunks, chunk => Assert.True(File.Exists(Path.Combine(root, "mic", chunk.File))));
    }
}
