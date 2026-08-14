using CoS.Capture;

namespace CoS.Capture.Tests;

public sealed class BandClassifierTests
{
    private readonly BandClassifier classifier = new(new(Threshold: 0.01, ReviewMargin: 0.002));

    [Fact]
    public void FullBandSpeechFixtureIsNear()
    {
        var samples = FixtureWav("full-band", Mix(48000, 1.0, (700, .6), (2500, .25), (8000, .3)));
        Assert.Equal(BandLabel.Near, classifier.Classify(samples, 48000).Label);
    }

    [Fact]
    public void BandLimitedSpeechFixtureIsFar()
    {
        var samples = FixtureWav("band-limited", Mix(48000, 1.0, (700, .6), (2500, .25)));
        Assert.Equal(BandLabel.Far, classifier.Classify(samples, 48000).Label);
    }

    [Fact]
    public void BroadbandMusicFixtureHasExpectedNearLabel()
    {
        var samples = FixtureWav("music", Mix(48000, 1.0, (220, .2), (880, .2), (3520, .2), (7040, .2), (11000, .2)));
        var result = classifier.Classify(samples, 48000);
        Assert.Equal(BandLabel.Near, result.Label);
        Assert.True(result.HighBandRatio > 0.01);
    }

    private static short[] Mix(int sampleRate, double seconds, params (double Frequency, double Amplitude)[] tones)
    {
        var output = new short[(int)(sampleRate * seconds)];
        for (var i = 0; i < output.Length; i++)
        {
            var value = tones.Sum(t => t.Amplitude * Math.Sin(2 * Math.PI * t.Frequency * i / sampleRate));
            output[i] = (short)Math.Clamp(value * 12000, short.MinValue, short.MaxValue);
        }
        return output;
    }

    private static short[] FixtureWav(string name, short[] samples)
    {
        var root = TestDirectory.Create();
        var pcm = samples.SelectMany(BitConverter.GetBytes).ToArray();
        using (var stream = File.Create(Path.Combine(root, name + ".wav")))
        {
            var format = new PcmFormat(48000);
            Span<byte> header = stackalloc byte[44];
            "RIFF"u8.CopyTo(header); BitConverter.TryWriteBytes(header[4..], 36 + pcm.Length);
            "WAVEfmt "u8.CopyTo(header[8..]); BitConverter.TryWriteBytes(header[16..], 16);
            BitConverter.TryWriteBytes(header[20..], (short)1); BitConverter.TryWriteBytes(header[22..], (short)1);
            BitConverter.TryWriteBytes(header[24..], 48000); BitConverter.TryWriteBytes(header[28..], format.BytesPerSecond);
            BitConverter.TryWriteBytes(header[32..], (short)2); BitConverter.TryWriteBytes(header[34..], (short)16);
            "data"u8.CopyTo(header[36..]); BitConverter.TryWriteBytes(header[40..], pcm.Length);
            stream.Write(header); stream.Write(pcm);
        }
        var bytes = File.ReadAllBytes(Path.Combine(root, name + ".wav"));
        return Enumerable.Range(0, (bytes.Length - 44) / 2).Select(i => BitConverter.ToInt16(bytes, 44 + i * 2)).ToArray();
    }
}
