using CoS.Capture;

namespace CoS.Capture.Tests;

public sealed class RingBufferTests
{
    [Fact]
    public void FlushReturnsMostRecentAlignedWindowInOrder()
    {
        var ring = new PcmRingBuffer(new PcmFormat(10, 16, 1), TimeSpan.FromSeconds(1));
        ring.Write(Enumerable.Range(0, 12).Select(i => (short)i).SelectMany(BitConverter.GetBytes).ToArray());

        var samples = Enumerable.Range(0, ring.Flush().Length / 2)
            .Select(i => BitConverter.ToInt16(ring.Flush(), i * 2)).ToArray();

        Assert.Equal(Enumerable.Range(2, 10).Select(i => (short)i), samples);
        Assert.Equal(24, ring.TotalBytesWritten);
    }
}
