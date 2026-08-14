using System.Buffers.Binary;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CoS.Capture;

internal sealed class Pcm16Converter
{
    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");
    private readonly BufferedWaveProvider buffered;
    private readonly ISampleProvider samples;

    public Pcm16Converter(WaveFormat input, int outputSampleRate)
    {
        buffered = new BufferedWaveProvider(input)
        {
            BufferDuration = TimeSpan.FromSeconds(2),
            DiscardOnBufferOverflow = false,
            ReadFully = false,
        };

        ISampleProvider provider = input is WaveFormatExtensible extensible
            && extensible.SubFormat == IeeeFloatSubFormat
            && input.BitsPerSample == 32
                ? new WaveToSampleProvider(new FormatOverrideWaveProvider(
                    buffered,
                    WaveFormat.CreateIeeeFloatWaveFormat(input.SampleRate, input.Channels)))
                : buffered.ToSampleProvider();

        provider = provider.WaveFormat.Channels switch
        {
            1 => provider,
            2 => new StereoToMonoSampleProvider(provider) { LeftVolume = 0.5f, RightVolume = 0.5f },
            _ => throw new NotSupportedException($"Only mono and stereo capture are supported, got {provider.WaveFormat.Channels} channels."),
        };
        samples = provider.WaveFormat.SampleRate == outputSampleRate
            ? provider
            : new WdlResamplingSampleProvider(provider, outputSampleRate);
    }

    public byte[] Convert(ReadOnlySpan<byte> input, int inputFrames, int inputSampleRate, int outputSampleRate)
    {
        buffered.AddSamples(input.ToArray(), 0, input.Length);
        var capacity = (int)Math.Ceiling(inputFrames * outputSampleRate / (double)inputSampleRate) + 256;
        var floats = new float[capacity];
        using var output = new MemoryStream(capacity * 2);
        while (true)
        {
            var read = samples.Read(floats, 0, floats.Length);
            if (read == 0) break;
            var pcm = new byte[read * 2];
            for (var index = 0; index < read; index++)
            {
                var value = (short)Math.Round(Math.Clamp(floats[index], -1f, 1f) * short.MaxValue);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(index * 2, 2), value);
            }
            output.Write(pcm);
            if (read < floats.Length) break;
        }
        return output.ToArray();
    }

    private sealed class FormatOverrideWaveProvider(IWaveProvider source, WaveFormat format) : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = format;
        public int Read(byte[] buffer, int offset, int count) => source.Read(buffer, offset, count);
    }
}
