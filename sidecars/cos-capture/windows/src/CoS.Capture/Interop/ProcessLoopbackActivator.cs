using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CoS.Capture.Interop;

internal static class ProcessLoopbackActivator
{
    private const string VirtualDevice = "VAD\\Process_Loopback";
    private static readonly Guid AudioClientId = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");

    public static async Task<ProcessLoopbackClient> ActivateAsync(uint processId, CancellationToken cancellationToken)
    {
        if (processId == Environment.ProcessId)
            throw new ArgumentException("The recorder's own PID is always excluded from process loopback.", nameof(processId));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            throw new PlatformNotSupportedException("Process loopback requires Windows build 20348 or later.");

        var parameters = new AudioClientActivationParams
        {
            ActivationType = AudioClientActivationType.ProcessLoopback,
            ProcessLoopbackParams = new AudioClientProcessLoopbackParams
            {
                TargetProcessId = processId,
                ProcessLoopbackMode = ProcessLoopbackMode.IncludeTargetProcessTree,
            },
        };
        var parameterPointer = Marshal.AllocHGlobal(Marshal.SizeOf<AudioClientActivationParams>());
        var variantPointer = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariantBlob>());
        try
        {
            Marshal.StructureToPtr(parameters, parameterPointer, false);
            var variant = new PropVariantBlob
            {
                VariantType = 65, // VT_BLOB
                Blob = new Blob { Size = (uint)Marshal.SizeOf<AudioClientActivationParams>(), Data = parameterPointer },
            };
            Marshal.StructureToPtr(variant, variantPointer, false);
            var completion = new ActivateCompletionHandler();
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync(
                VirtualDevice,
                in AudioClientId,
                variantPointer,
                completion,
                out var operation));
            GC.KeepAlive(operation);
            var client = await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new ProcessLoopbackClient(client);
        }
        finally
        {
            Marshal.FreeHGlobal(variantPointer);
            Marshal.FreeHGlobal(parameterPointer);
        }
    }

    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(
        string deviceInterfacePath,
        in Guid interfaceId,
        IntPtr activationParameters,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation operation);

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientActivationParams
    {
        public AudioClientActivationType ActivationType;
        public AudioClientProcessLoopbackParams ProcessLoopbackParams;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientProcessLoopbackParams
    {
        public uint TargetProcessId;
        public ProcessLoopbackMode ProcessLoopbackMode;
    }

    private enum AudioClientActivationType { Default, ProcessLoopback }
    private enum ProcessLoopbackMode { IncludeTargetProcessTree, ExcludeTargetProcessTree }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public uint Size;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariantBlob
    {
        public ushort VariantType;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public Blob Blob;
    }

    [ComImport]
    [Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceCompletionHandler
    {
        [PreserveSig]
        int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
    }

    [ComImport]
    [Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivateAudioInterfaceAsyncOperation
    {
        [PreserveSig]
        int GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class ActivateCompletionHandler : IActivateAudioInterfaceCompletionHandler
    {
        private readonly TaskCompletionSource<IAudioClientNative> completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IAudioClientNative> Task => completion.Task;

        public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation)
        {
            try
            {
                Marshal.ThrowExceptionForHR(operation.GetActivateResult(out var result, out var activated));
                Marshal.ThrowExceptionForHR(result);
                completion.TrySetResult((IAudioClientNative)activated);
                return 0;
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
                return Marshal.GetHRForException(exception);
            }
        }
    }
}

internal sealed class ProcessLoopbackClient : IDisposable
{
    private static readonly Guid CaptureClientId = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    private readonly IAudioClientNative client;
    private IAudioCaptureClientNative? capture;

    public ProcessLoopbackClient(IAudioClientNative client) => this.client = client;

    public WaveFormat Initialize()
    {
        Marshal.ThrowExceptionForHR(client.GetMixFormat(out var formatPointer));
        WaveFormat format;
        try { format = WaveFormat.MarshalFromPtr(formatPointer); }
        finally { Marshal.FreeCoTaskMem(formatPointer); }
        var marshalledFormat = WaveFormat.MarshalToPtr(format);
        try
        {
            Marshal.ThrowExceptionForHR(client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback,
                1_000_000, 0, marshalledFormat, Guid.Empty));
        }
        finally { Marshal.FreeHGlobal(marshalledFormat); }
        Marshal.ThrowExceptionForHR(client.GetService(in CaptureClientId, out var capturePointer));
        try { capture = (IAudioCaptureClientNative)Marshal.GetObjectForIUnknown(capturePointer); }
        finally { Marshal.Release(capturePointer); }
        return format;
    }

    public void Start() => Marshal.ThrowExceptionForHR(client.Start());
    public void Stop() => Marshal.ThrowExceptionForHR(client.Stop());
    public int NextPacketSize() { Marshal.ThrowExceptionForHR(capture!.GetNextPacketSize(out var frames)); return frames; }

    public IntPtr GetBuffer(out int frames, out AudioClientBufferFlags flags)
    {
        Marshal.ThrowExceptionForHR(capture!.GetBuffer(out var data, out frames, out flags, out _, out _));
        return data;
    }

    public void ReleaseBuffer(int frames) => Marshal.ThrowExceptionForHR(capture!.ReleaseBuffer(frames));

    public void Dispose()
    {
        if (capture is not null) Marshal.FinalReleaseComObject(capture);
        Marshal.FinalReleaseComObject(client);
    }
}

[ComImport]
[Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClientNative
{
    [PreserveSig] int Initialize(AudioClientShareMode shareMode, AudioClientStreamFlags streamFlags,
        long bufferDuration, long periodicity, IntPtr format, in Guid sessionGuid);
    [PreserveSig] int GetBufferSize(out uint bufferSize);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out int padding);
    [PreserveSig] int IsFormatSupported(AudioClientShareMode shareMode, IntPtr format, out IntPtr closestMatch);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr eventHandle);
    [PreserveSig] int GetService(in Guid interfaceId, out IntPtr service);
}

[ComImport]
[Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClientNative
{
    [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out AudioClientBufferFlags flags,
        out long devicePosition, out long qpcPosition);
    [PreserveSig] int ReleaseBuffer(int frames);
    [PreserveSig] int GetNextPacketSize(out int frames);
}
