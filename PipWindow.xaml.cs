using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnyPip.Capture;
using AnyPip.Native;

namespace AnyPip;

public partial class PipWindow : Window
{
    private readonly string _geometryKey;
    private readonly IntPtr _sourceHwnd;
    private readonly Rect _aspectRect;
    private readonly bool _isRegion;
    private readonly bool _freezeOnClosed;
    private readonly WindowCapture _capture;
    private WriteableBitmap? _bitmap;
    private bool _closed;

    public PipWindow(WindowEntry entry, int index)
        : this(entry, null, index)
    {
    }

    public PipWindow(WindowEntry entry, Int32Rect? crop, int index)
    {
        InitializeComponent();
        _sourceHwnd = entry.Hwnd;
        _isRegion = crop != null;
        _freezeOnClosed = crop != null;
        _geometryKey = crop is { } c
            ? $"{entry.AppKey}:crop:{c.X}:{c.Y}:{c.Width}:{c.Height}"
            : entry.AppKey;
        _aspectRect = crop is { } cr
            ? new Rect(0, 0, cr.Width, cr.Height)
            : GetSourceRect(entry.Hwnd);
        TitleText.Text = crop is { } cc
            ? $"{entry.Title} — area {cc.Width}×{cc.Height}"
            : entry.Title;

        PlaceWindow(index);

        _capture = new WindowCapture(entry.Hwnd, crop);
        _capture.FrameArrived += OnFrameArrived;
        _capture.Closed += OnSourceClosed;
        Closed += (_, _) =>
        {
            _closed = true;
            _capture.Dispose();
        };
    }

    private static Rect GetSourceRect(IntPtr hwnd)
    {
        if (NativeMethods.GetWindowRect(hwnd, out var r))
        {
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w > 0 && h > 0)
                return new Rect(0, 0, w, h);
        }
        return new Rect(0, 0, 16, 9);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source)
            source.AddHook(WndProc);
    }

    private const int WM_EXITSIZEMOVE = 0x0232;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_EXITSIZEMOVE)
            SaveGeometry();
        return IntPtr.Zero;
    }

    private void SaveGeometry()
    {
        if (_closed) return;
        PipGeometryStore.Set(_geometryKey, new PipGeometry(Left, Top, Width, Height));
    }

    private void PlaceWindow(int index)
    {
        var saved = PipGeometryStore.Get(_geometryKey);
        if (saved != null && IsOnScreen(saved))
        {
            Left = saved.Left;
            Top = saved.Top;
            Width = Math.Max(MinWidth, saved.Width);
            Height = Math.Max(MinHeight, saved.Height);
            return;
        }

        double width = _isRegion
            ? Math.Clamp(_aspectRect.Width, 240, 640)
            : Math.Min(480, Math.Max(240, _aspectRect.Width * 0.35));
        double height = width * _aspectRect.Height / Math.Max(1, _aspectRect.Width);
        Width = width;
        Height = Math.Clamp(height, MinHeight, 640);

        var area = SystemParameters.WorkArea;
        int offset = (index % 6) * 32;
        Left = area.Right - Width - 24 - offset;
        Top = area.Bottom - Height - 24 - offset;
    }

    private static bool IsOnScreen(PipGeometry g)
    {
        var virtualScreen = new Rect(
            SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var window = new Rect(g.Left, g.Top, g.Width, g.Height);
        window.Intersect(virtualScreen);
        return window.Width >= 80 && window.Height >= 60;
    }

    private void OnFrameArrived(FrameData frame)
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(() => UpdateFrame(frame));
    }

    private void UpdateFrame(FrameData frame)
    {
        if (_closed) return;
        if (_bitmap == null || _bitmap.PixelWidth != frame.Width || _bitmap.PixelHeight != frame.Height)
        {
            _bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
            VideoImage.Source = _bitmap;
            PlaceholderText.Visibility = Visibility.Collapsed;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height),
            frame.Pixels, frame.Width * 4, 0);
    }

    private void OnSourceClosed()
    {
        // Region mode: keep the last frame even if the source is minimized/tray/closed.
        if (_closed || _freezeOnClosed) return;
        Dispatcher.BeginInvoke(Close);
    }

    private void Grid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            FocusSource();
            return;
        }
        try { DragMove(); } catch { }
        SaveGeometry();
    }

    private void Grid_MouseEnter(object sender, MouseEventArgs e) => OverlayBar.Visibility = Visibility.Visible;

    private void Grid_MouseLeave(object sender, MouseEventArgs e) => OverlayBar.Visibility = Visibility.Collapsed;

    private void Focus_Click(object sender, RoutedEventArgs e) => FocusSource();

    private void FocusSource()
    {
        if (_sourceHwnd == IntPtr.Zero || !NativeMethods.IsWindow(_sourceHwnd)) return;
        if (NativeMethods.IsIconic(_sourceHwnd))
            NativeMethods.ShowWindow(_sourceHwnd, NativeMethods.SW_RESTORE);
        NativeMethods.SetForegroundWindow(_sourceHwnd);
    }

    private void Picker_Click(object sender, RoutedEventArgs e)
    {
        var main = Application.Current.MainWindow;
        if (main == null || !main.IsLoaded)
        {
            main = new MainWindow();
            Application.Current.MainWindow = main;
        }
        main.Show();
        main.Activate();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}