using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace CoS.Capture.Interop;

internal static class WasapiRawClientFactory
{
    public static AudioClient Create(MMDevice device)
    {
        var audioClient = device.AudioClient;
        var field = typeof(AudioClient).GetField("audioClientInterface", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("NAudio audio-client internals changed; RAW mode cannot be guaranteed.");
        var client2 = field.GetValue(audioClient) as IAudioClient2Raw
            ?? throw new InvalidOperationException("The endpoint does not expose IAudioClient2, required for RAW capture.");
        var properties = new AudioClientProperties
        {
            cbSize = (uint)Marshal.SizeOf<AudioClientProperties>(),
            bIsOffload = 0,
            eCategory = AudioStreamCategory.Other,
            Options = AudioClientStreamOptions.Raw,
        };
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<AudioClientProperties>());
        try
        {
            Marshal.StructureToPtr(properties, pointer, false);
            Marshal.ThrowExceptionForHR(client2.SetClientProperties(pointer));
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
        return audioClient;
    }

    [ComImport]
    [Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient2Raw
    {
        [PreserveSig] int Initialize(AudioClientShareMode shareMode, AudioClientStreamFlags streamFlags,
            long bufferDuration, long periodicity, IntPtr format, in Guid audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint bufferSize);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out int currentPadding);
        [PreserveSig] int IsFormatSupported(AudioClientShareMode shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr deviceFormat);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(in Guid interfaceId, out IntPtr interfacePointer);
        [PreserveSig] int IsOffloadCapable(AudioStreamCategory category, out int offloadCapable);
        [PreserveSig] int SetClientProperties(IntPtr properties);
        [PreserveSig] int GetBufferSizeLimits(IntPtr format, [MarshalAs(UnmanagedType.Bool)] bool eventDriven,
            out long minimumDuration, out long maximumDuration);
    }
}
