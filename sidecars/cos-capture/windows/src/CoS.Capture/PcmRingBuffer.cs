namespace CoS.Capture;

/// <summary>Single-producer PCM ring. The producer never takes a lock.</summary>
public sealed class PcmRingBuffer
{
    private readonly byte[] buffer;
    private long publishedBytes;

    public PcmRingBuffer(PcmFormat format, TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        Format = format;
        var requested = checked((long)Math.Ceiling(format.BytesPerSecond * duration.TotalSeconds));
        Capacity = checked((int)(requested - requested % format.BlockAlign));
        buffer = new byte[Capacity];
    }

    public PcmFormat Format { get; }
    public int Capacity { get; }
    public long TotalBytesWritten => Volatile.Read(ref publishedBytes);

    public void Write(ReadOnlySpan<byte> pcm)
    {
        if (pcm.Length % Format.BlockAlign != 0)
            throw new ArgumentException("PCM length must align to complete samples.", nameof(pcm));

        var incomingLength = pcm.Length;
        var before = Volatile.Read(ref publishedBytes);
        if (incomingLength >= Capacity)
        {
            pcm = pcm[^Capacity..];
        }

        var droppedPrefix = incomingLength - pcm.Length;
        var offset = (int)((before + droppedPrefix) % Capacity);
        var first = Math.Min(pcm.Length, Capacity - offset);
        pcm[..first].CopyTo(buffer.AsSpan(offset, first));
        pcm[first..].CopyTo(buffer);
        Volatile.Write(ref publishedBytes, before + incomingLength);
    }

    public byte[] Flush()
    {
        // Retry if the producer publishes during the copy. The producer remains lock-free.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var end = Volatile.Read(ref publishedBytes);
            var count = (int)Math.Min(end, Capacity);
            var start = end - count;
            var result = new byte[count];
            var offset = (int)(start % Capacity);
            var first = Math.Min(count, Capacity - offset);
            buffer.AsSpan(offset, first).CopyTo(result);
            buffer.AsSpan(0, count - first).CopyTo(result.AsSpan(first));
            if (end == Volatile.Read(ref publishedBytes)) return result;
        }

        throw new InvalidOperationException("Unable to take a stable ring-buffer snapshot.");
    }
}
