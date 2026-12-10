using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AnyPip.Capture;

public sealed class FrameData
{
    public required byte[] Pixels { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
}

public sealed class WindowCapture : IDisposable
{
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const uint D3D11_MAP_READ = 1;
    private const int B8G8R8A8UIntNormalized = 87;
    private const int FrameIntervalMs = 25; // ~40 fps cap

    private static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _winrtDevice;
    private IntPtr _itemPtr;
    private ICaptureItem _item = null!;
    private IntPtr _poolPtr;
    private ICaptureFramePool _pool = null!;
    private IntPtr _sessionPtr;
    private ICaptureSession _session = null!;
    private long _closedToken;
    private long _frameToken;
    private ClosedHandler _closedHandler = null!;
    private FrameHandler _frameHandler = null!;
    private CreateTexture2DDelegate _createTexture2D = null!;
    private CopyResourceDelegate _copyResource = null!;
    private MapDelegate _map = null!;
    private UnmapDelegate _unmap = null!;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Int32Rect? _crop;

    private SizeInt32 _poolSize;
    private IntPtr _stagingTexture;
    private SizeInt32 _stagingSize;
    private long _lastFrameTicks;
    private int _busy;
    private bool _disposed;

    public event Action<FrameData>? FrameArrived;
    public event Action? Closed;

    public WindowCapture(IntPtr hwnd, System.Windows.Int32Rect? crop = null)
    {
        _crop = crop;
        if (!CaptureActivation.IsSupported())
            throw new PlatformNotSupportedException("Windows.Graphics.Capture is not supported on this system (requires Windows 10 1903+).");

        // WinRT capture objects must be created on an MTA thread; creating them on the
        // STA UI thread makes cross-thread frame callbacks fail (RPC_E_WRONG_THREAD).
        Exception? initEx = null;
        var thread = new Thread(() =>
        {
            try { Initialize(hwnd); }
            catch (Exception ex) { initEx = ex; }
        });
        thread.SetApartmentState(ApartmentState.MTA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        if (initEx != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(initEx).Throw();
    }

    private void Initialize(IntPtr hwnd)
    {
        CaptureActivation.InitializeMta();
        _d3dDevice = CreateD3DDevice(out _d3dContext);
        _winrtDevice = CreateWinRTDevice(_d3dDevice);

        _createTexture2D = GetVtblMethod<CreateTexture2DDelegate>(_d3dDevice, 5);
        _copyResource = GetVtblMethod<CopyResourceDelegate>(_d3dContext, 47);
        _map = GetVtblMethod<MapDelegate>(_d3dContext, 14);
        _unmap = GetVtblMethod<UnmapDelegate>(_d3dContext, 15);

        IntPtr factory = CaptureActivation.Activate("Windows.Graphics.Capture.GraphicsCaptureItem",
            IID_IGraphicsCaptureItemInterop);
        var interop = CaptureActivation.Wrap<IGraphicsCaptureItemInterop>(factory);
        Guid iid = IID_IGraphicsCaptureItem;
        _itemPtr = interop.CreateForWindow(hwnd, ref iid);
        _item = (ICaptureItem)Marshal.GetObjectForIUnknown(_itemPtr);
        _closedHandler = new ClosedHandler(() => Closed?.Invoke());
        IntPtr closedPtr = Marshal.GetComInterfaceForObject(_closedHandler, typeof(IClosedHandler));
        _item.add_Closed(closedPtr, out _closedToken); Marshal.Release(closedPtr);

        _poolSize = _item.get_Size(); CreatePoolAndSession();
    }

    private void CreatePoolAndSession()
    {
        IntPtr factory = CaptureActivation.Activate("Windows.Graphics.Capture.Direct3D11CaptureFramePool",
            typeof(ICaptureFramePoolStatics2).GUID);
        var statics = CaptureActivation.Wrap<ICaptureFramePoolStatics2>(factory);
        _poolPtr = statics.CreateFreeThreaded(_winrtDevice, B8G8R8A8UIntNormalized, 2, _poolSize); _pool = (ICaptureFramePool)Marshal.GetObjectForIUnknown(_poolPtr);
        _frameHandler = new FrameHandler(OnFrameArrived);
        IntPtr framePtr = Marshal.GetComInterfaceForObject(_frameHandler, typeof(IFrameHandler));
        _pool.add_FrameArrived(framePtr, out _frameToken); Marshal.Release(framePtr);

        _sessionPtr = _pool.CreateCaptureSession(_itemPtr);
        _session = (ICaptureSession)Marshal.GetObjectForIUnknown(_sessionPtr);
        ApplyCursorCapture();
        _session.StartCapture(); }

    private void ApplyCursorCapture()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return;
        if (Marshal.QueryInterface(_sessionPtr, typeof(ICaptureSession2).GUID, out IntPtr session2) < 0)
            return;
        try
        {
            var cursor = CaptureActivation.Wrap<ICaptureSession2>(session2);
            cursor.put_IsCursorCaptureEnabled(0);
        }
        catch (COMException) { /* property unavailable on older Windows builds */ }
    }

    private static IntPtr CreateD3DDevice(out IntPtr context)
    {
        const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
        foreach (int driverType in new[] { 1 /* HARDWARE */, 5 /* WARP */ })
        {
            int hr = D3D11CreateDevice(
                IntPtr.Zero, driverType, IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                IntPtr.Zero, 0, 7, out IntPtr device, out _, out context);
            if (hr >= 0)
                return device;
        }
        throw new InvalidOperationException("Failed to create Direct3D 11 device.");
    }

    private static IntPtr CreateWinRTDevice(IntPtr d3dDevice)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3dDevice, IID_IDXGIDevice, out IntPtr dxgiDevice));
        try
        {
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out IntPtr inspectable));
            return inspectable;
        }
        finally
        {
            Marshal.Release(dxgiDevice);
        }
    }

    private void OnFrameArrived()
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        IntPtr framePtr = IntPtr.Zero;
        ICaptureFrame? frame = null;
        try
        {
            framePtr = _pool.TryGetNextFrame(); if (framePtr == IntPtr.Zero) return;
            frame = (ICaptureFrame)Marshal.GetObjectForIUnknown(framePtr);

            var size = frame.get_ContentSize(); if (size.Width <= 0 || size.Height <= 0) return;

            if (size.Width != _poolSize.Width || size.Height != _poolSize.Height)
            {
                RecreatePool(size);
                return;
            }

            long now = _clock.ElapsedMilliseconds;
            if (_lastFrameTicks != 0 && now - _lastFrameTicks < FrameIntervalMs) return;

            IntPtr surfacePtr = frame.get_Surface();
            if (surfacePtr == IntPtr.Zero) return;
            IntPtr texture = IntPtr.Zero;
            try
            {
                var access = (IDirect3DDxgiInterfaceAccess)Marshal.GetObjectForIUnknown(surfacePtr);
                try
                {
                    Guid iid = IID_ID3D11Texture2D;
                    texture = access.GetInterface(ref iid);
                }
                finally
                {
                    Marshal.ReleaseComObject(access);
                }
                if (texture == IntPtr.Zero) return;

                EnsureStagingTexture(size);
                _copyResource(_d3dContext, _stagingTexture, texture);

                int hr = _map(_d3dContext, _stagingTexture, 0, D3D11_MAP_READ, 0, out var mapped); if (hr < 0) return;
                try
                {
                    int cx = 0, cy = 0, cw = size.Width, ch = size.Height;
                    if (_crop is { } c)
                    {
                        cx = Math.Clamp(c.X, 0, size.Width - 1);
                        cy = Math.Clamp(c.Y, 0, size.Height - 1);
                        cw = Math.Min(c.Width, size.Width - cx);
                        ch = Math.Min(c.Height, size.Height - cy);
                        if (cw <= 0 || ch <= 0) return;
                    }
                    int outStride = cw * 4;
                    var pixels = new byte[ch * outStride];
                    for (int y = 0; y < ch; y++)
                        Marshal.Copy(IntPtr.Add(mapped.pData, (cy + y) * (int)mapped.RowPitch + cx * 4),
                            pixels, y * outStride, outStride);
                    _lastFrameTicks = now;
                    FrameArrived?.Invoke(new FrameData { Pixels = pixels, Width = cw, Height = ch });
                }
                finally
                {
                    _unmap(_d3dContext, _stagingTexture, 0);
                }
            }
            finally
            {
                Marshal.Release(surfacePtr);
                if (texture != IntPtr.Zero) Marshal.Release(texture);
            }
        }
        catch (ObjectDisposedException) { }
        catch (COMException) { }
        finally
        {
            if (frame != null) Marshal.ReleaseComObject(frame);
            if (framePtr != IntPtr.Zero) Marshal.Release(framePtr);
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private void RecreatePool(SizeInt32 size)
    {
        // Recreate resets buffers in place; destroying the pool from inside its
        // own FrameArrived callback frees native state still in use (access violation).
        _pool.Recreate(_winrtDevice, B8G8R8A8UIntNormalized, 2, size);
        _poolSize = size;
    }

    private void ReleasePoolAndSession()
    {
        try { _pool.remove_FrameArrived(_frameToken); } catch (COMException) { }
        Marshal.ReleaseComObject(_session);
        Marshal.Release(_sessionPtr);
        Marshal.ReleaseComObject(_pool);
        Marshal.Release(_poolPtr);
    }

    private void EnsureStagingTexture(SizeInt32 size)
    {
        if (_stagingTexture != IntPtr.Zero &&
            size.Width == _stagingSize.Width && size.Height == _stagingSize.Height)
            return;

        if (_stagingTexture != IntPtr.Zero)
        {
            Marshal.Release(_stagingTexture);
            _stagingTexture = IntPtr.Zero;
        }

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)size.Width,
            Height = (uint)size.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleCount = 1,
            SampleQuality = 0,
            Usage = D3D11_USAGE_STAGING,
            BindFlags = 0,
            CPUAccessFlags = D3D11_CPU_ACCESS_READ,
            MiscFlags = 0,
        };
        Marshal.ThrowExceptionForHR(_createTexture2D(_d3dDevice, ref desc, IntPtr.Zero, out _stagingTexture));
        _stagingSize = size;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _item.remove_Closed(_closedToken); } catch (COMException) { }
        try { ReleasePoolAndSession(); } catch (COMException) { }
        Marshal.ReleaseComObject(_item);
        Marshal.Release(_itemPtr);
        if (_stagingTexture != IntPtr.Zero) Marshal.Release(_stagingTexture);
        Marshal.Release(_d3dContext);
        Marshal.Release(_d3dDevice);
        Marshal.Release(_winrtDevice);
    }

    private static T GetVtblMethod<T>(IntPtr comPtr, int slot) where T : Delegate
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comPtr);
        IntPtr fn = Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter, int driverType, IntPtr software, uint flags,
        IntPtr pFeatureLevels, int featureLevels, uint sdkVersion,
        out IntPtr ppDevice, out int pFeatureLevel, out IntPtr ppImmediateContext);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        IntPtr CreateForMonitor(IntPtr monitor, ref Guid iid);
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface(ref Guid iid);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format;
        public uint SampleCount, SampleQuality;
        public uint Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedSubresource
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateTexture2DDelegate(IntPtr device, ref D3D11_TEXTURE2D_DESC desc, IntPtr initialData, out IntPtr texture);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void CopyResourceDelegate(IntPtr context, IntPtr dst, IntPtr src);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MapDelegate(IntPtr context, IntPtr resource, uint subresource, uint mapType, uint flags, out MappedSubresource mapped);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UnmapDelegate(IntPtr context, IntPtr resource, uint subresource);
}