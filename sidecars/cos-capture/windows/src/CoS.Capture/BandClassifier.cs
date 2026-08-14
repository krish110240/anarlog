using System.Numerics;

namespace CoS.Capture;

public enum BandLabel { Far, Near }

public sealed record BandClassifierOptions(double Threshold = 0.015, double ReviewMargin = 0.005);
public sealed record BandClassification(BandLabel Label, double HighBandRatio, double Confidence, bool RequiresReview);

public sealed class BandClassifier(BandClassifierOptions? options = null)
{
    private readonly BandClassifierOptions options = options ?? new();

    public BandClassification Classify(ReadOnlySpan<short> pcm, int sampleRate)
    {
        if (sampleRate < 16000) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (pcm.Length < 256) throw new ArgumentException("At least 256 samples are required.", nameof(pcm));
        var size = 1;
        while (size * 2 <= Math.Min(pcm.Length, 8192)) size *= 2;
        var spectrum = new Complex[size];
        for (var i = 0; i < size; i++)
        {
            var window = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (size - 1));
            spectrum[i] = pcm[i] / 32768d * window;
        }
        Fft(spectrum);
        double total = 0, high = 0;
        for (var bin = 1; bin < size / 2; bin++)
        {
            var frequency = (double)bin * sampleRate / size;
            if (frequency < 250) continue;
            var energy = spectrum[bin].Magnitude * spectrum[bin].Magnitude;
            total += energy;
            if (frequency >= 6000) high += energy;
        }
        var ratio = total <= double.Epsilon ? 0 : high / total;
        var distance = Math.Abs(ratio - options.Threshold);
        var confidence = Math.Clamp(distance / Math.Max(options.Threshold, double.Epsilon), 0, 1);
        return new(ratio >= options.Threshold ? BandLabel.Near : BandLabel.Far, ratio, confidence,
            distance <= options.ReviewMargin);
    }

    private static void Fft(Complex[] values)
    {
        var n = values.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (values[i], values[j]) = (values[j], values[i]);
        }
        for (var length = 2; length <= n; length <<= 1)
        {
            var root = Complex.FromPolarCoordinates(1, -2 * Math.PI / length);
            for (var start = 0; start < n; start += length)
            {
                var w = Complex.One;
                for (var j = 0; j < length / 2; j++)
                {
                    var even = values[start + j];
                    var odd = values[start + j + length / 2] * w;
                    values[start + j] = even + odd;
                    values[start + j + length / 2] = even - odd;
                    w *= root;
                }
            }
        }
    }
}
