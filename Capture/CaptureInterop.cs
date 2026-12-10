using System.Runtime.InteropServices;

namespace AnyPip.Capture;

// Hand-rolled COM interop for Windows.Graphics.Capture so the app does not need
// the ~25 MB full Windows SDK WinRT projection. Vtbl layouts follow the WinRT
// ABI: IUnknown slots 0-2, IInspectable slots 3-5, interface methods from 6.
[StructLayout(LayoutKind.Sequential)]
public struct SizeInt32
{
    public int Width;
    public int Height;
}

// WinRT delegates are IUnknown-based (not IInspectable): vtbl slot 3 is Invoke.
// IIDs are the parameterized-instance GUIDs of TypedEventHandler<TSender, object>.
[ComImport]
[Guid("B055D0C5-CC4E-5C6E-9BDC-39B870AC6B04")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IClosedHandler
{
    [PreserveSig] int Invoke(IntPtr sender, IntPtr args);
}

[ComImport]
[Guid("55DB4D65-B911-5F05-9E31-2238770E7508")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IFrameHandler
{
    [PreserveSig] int Invoke(IntPtr sender, IntPtr args);
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class ClosedHandler : IClosedHandler
{
    private readonly Action _action;
    public ClosedHandler(Action action) => _action = action;
    public int Invoke(IntPtr sender, IntPtr args)
    {
        try { _action(); return 0; }
        catch { return unchecked((int)0x80004005); }
    }
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class FrameHandler : IFrameHandler
{
    private readonly Action _action;
    public FrameHandler(Action action) => _action = action;
    public int Invoke(IntPtr sender, IntPtr args)
    {
        try { _action(); return 0; }
        catch { return unchecked((int)0x80004005); }
    }
}

[ComImport]
[Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICaptureItem
{
    [PreserveSig] int GetIids(out int count, out IntPtr iids);
    [PreserveSig] int GetRuntimeClassName(out IntPtr name);
    [PreserveSig] int GetTrustLevel(out int level);
    [PreserveSig] int get_DisplayName(out IntPtr name);
    SizeInt32 get_Size();
    void add_Closed(IntPtr handler, out long token);
    void remove_Closed(long token);
}

[ComImport]
[Guid("24EB6D22-1975-422E-82E7-780DBD8DDF24")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICaptureFramePool
{
    [PreserveSig] int GetIids(out int count, out IntPtr iids);
    [PreserveSig] int GetRuntimeClassName(out IntPtr name);
    [PreserveSig] int GetTrustLevel(out int level);
    void Recreate(IntPtr device, int pixelFormat, int numberOfBuffers, SizeInt32 size);
    IntPtr TryGetNextFrame();
    void add_FrameArrived(IntPtr handler, out long token);
    void remove_FrameArrived(long token);
    IntPtr CreateCaptureSession(IntPtr item);
    [PreserveSig] int get_DispatcherQueue(out IntPtr queue);
}

[ComImport]
[Guid("589B103F-6BBC-5DF5-A991-02E28B3B66D5")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICaptureFramePoolStatics2
{
    [PreserveSig] int GetIids(out int count, out IntPtr iids);
    [PreserveSig] int GetRuntimeClassName(out IntPtr name);
    [PreserveSig] int GetTrustLevel(out int level);
    IntPtr CreateFreeThreaded(IntPtr device, int pixelFormat, int numberOfBuffers, SizeInt32 size);
}

[ComImport]
[Guid("FA50C623-38DA-4B32-ACF3-FA9734AD800E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICaptureFrame
{
    [PreserveSig] int GetIids(out int count, out IntPtr iids);
    [PreserveSig] int GetRuntimeClassName(out IntPtr name);
    [PreserveSig] int GetTrustLevel(out int level);
    IntPtr get_Surface();
    [PreserveSig] int get_SystemRelativeTime(out long time);
    SizeInt32 get_ContentSize();
}

[ComImport]
[Guid("814E42A9-F70F-4AD7-939B-FDDCC6EB880D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICaptureSession
{
    [PreserveSig] int GetIids(out int count, out IntPtr iids);
    [PreserveSig] int GetRuntimeClassName(out IntPtr name);
    [PreserveSig] int GetTrustLevel(out int level);
    void StartCapture();
}

[ComImport]
[Guid("2C39AE40-7D2E-5044-804E-8B6799D4CF9E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICaptureSession2
{
    [PreserveSig] int GetIids(out int count, out IntPtr iids);
    [PreserveSig] int GetRuntimeClassName(out IntPtr name);
    [PreserveSig] int GetTrustLevel(out int level);
    [PreserveSig] int get_IsCursorCaptureEnabled(out byte value);
    [PreserveSig] int put_IsCursorCaptureEnabled(byte value);
}

[ComImport]
[Guid("2224A540-5974-49AA-B232-0882536F4CB5")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface ICaptureSessionStatics
{
    [PreserveSig] int GetIids(out int count, out IntPtr iids);
    [PreserveSig] int GetRuntimeClassName(out IntPtr name);
    [PreserveSig] int GetTrustLevel(out int level);
    [PreserveSig] int IsSupported(out byte value);
}

public static class CaptureActivation
{
    public static bool IsSupported()
    {
        IntPtr factory = Activate("Windows.Graphics.Capture.GraphicsCaptureSession",
            typeof(ICaptureSessionStatics).GUID);
        try
        {
            var statics = (ICaptureSessionStatics)Marshal.GetObjectForIUnknown(factory);
            Marshal.ThrowExceptionForHR(statics.IsSupported(out byte supported));
            return supported != 0;
        }
        finally
        {
            Marshal.Release(factory);
        }
    }

    public static IntPtr Activate(string runtimeClass, Guid iid)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(runtimeClass, runtimeClass.Length, out IntPtr name));
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, ref iid, out IntPtr factory));
            return factory;
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    public static T Wrap<T>(IntPtr ptr) where T : class
    {
        try
        {
            return (T)Marshal.GetObjectForIUnknown(ptr);
        }
        finally
        {
            Marshal.Release(ptr);
        }
    }

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int apartmentType);

    [DllImport("combase.dll")]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string source, int length, out IntPtr result);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr value);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    // RO_INIT_MULTITHREADED = 1; the thread is already MTA so S_FALSE is expected.
    public static void InitializeMta() => Marshal.ThrowExceptionForHR(RoInitialize(1));
}