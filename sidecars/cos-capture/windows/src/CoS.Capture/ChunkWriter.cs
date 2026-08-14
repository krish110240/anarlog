using System.Buffers.Binary;
using System.Text.Json;

namespace CoS.Capture;

public sealed class ChunkWriter : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string directory;
    private readonly string manifestPath;
    private readonly int chunkBytes;
    private readonly List<byte> pending;
    private bool completed;
    private long nextSample;

    public ChunkWriter(string sessionDirectory, string sessionId, string channel, PcmFormat format, TimeSpan? chunkDuration = null)
    {
        Format = format;
        directory = Path.Combine(sessionDirectory, channel);
        Directory.CreateDirectory(directory);
        manifestPath = Path.Combine(directory, "session.json");
        var duration = chunkDuration ?? TimeSpan.FromSeconds(10);
        chunkBytes = checked((int)(format.BytesPerSecond * duration.TotalSeconds));
        chunkBytes -= chunkBytes % format.BlockAlign;
        pending = new List<byte>(chunkBytes);
        Manifest = new SessionManifest
        {
            SessionId = sessionId,
            Channel = channel,
            Format = format,
            StartedAt = DateTimeOffset.UtcNow,
        };
        PersistManifest();
    }

    public PcmFormat Format { get; }
    public SessionManifest Manifest { get; }

    public void Write(ReadOnlySpan<byte> pcm)
    {
        ObjectDisposedException.ThrowIf(completed, this);
        if (pcm.Length % Format.BlockAlign != 0)
            throw new ArgumentException("PCM length must align to complete samples.", nameof(pcm));
        pending.AddRange(pcm.ToArray());
        while (pending.Count >= chunkBytes)
        {
            var chunk = pending.GetRange(0, chunkBytes).ToArray();
            pending.RemoveRange(0, chunkBytes);
            CommitChunk(chunk);
        }
    }

    public void RecordDiscontinuity(string reason)
    {
        Manifest.Discontinuities.Add(new DiscontinuityManifestEntry(DateTimeOffset.UtcNow, reason));
        PersistManifest();
    }

    public void Complete()
    {
        if (completed) return;
        if (pending.Count > 0) CommitChunk(pending.ToArray());
        pending.Clear();
        Manifest.EndedAt = DateTimeOffset.UtcNow;
        PersistManifest();
        completed = true;
    }

    private void CommitChunk(byte[] pcm)
    {
        var sequence = Manifest.Chunks.Count;
        var fileName = $"chunk-{sequence:D5}.wav";
        var finalPath = Path.Combine(directory, fileName);
        var temporaryPath = finalPath + ".tmp";
        using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
        {
            WriteWave(stream, Format, pcm);
            stream.Flush(true);
        }
        File.Move(temporaryPath, finalPath);
        var samples = pcm.Length / Format.BlockAlign;
        Manifest.Chunks.Add(new ChunkManifestEntry(sequence, fileName, nextSample, samples, DateTimeOffset.UtcNow));
        nextSample += samples;
        PersistManifest();
    }

    private void PersistManifest()
    {
        var temporary = manifestPath + ".tmp";
        var json = JsonSerializer.SerializeToUtf8Bytes(Manifest, JsonOptions);
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            stream.Write(json);
            stream.Flush(true);
        }
        File.Move(temporary, manifestPath, true);
    }

    internal static void WriteWave(Stream stream, PcmFormat format, ReadOnlySpan<byte> pcm)
    {
        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + pcm.Length);
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], format.Channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], format.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], format.BytesPerSecond);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], (short)format.BlockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], format.BitsPerSample);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], pcm.Length);
        stream.Write(header);
        stream.Write(pcm);
    }

    public ValueTask DisposeAsync()
    {
        Complete();
        return ValueTask.CompletedTask;
    }
}
