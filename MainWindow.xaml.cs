using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using AnyPip.Native;

namespace AnyPip;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<WindowEntry> _windows = new();
    private readonly CollectionViewSource _view = new();
    private readonly Dictionary<IntPtr, PipWindow> _pips = new();
    private readonly Dictionary<string, PipWindow> _regionPips = new();
    private string _filter = "";

    public MainWindow()
    {
        InitializeComponent();
        _view.Source = _windows;
        _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(WindowEntry.AppKey)));
        _view.Filter += (_, e) => e.Accepted = Matches((WindowEntry)e.Item);
        WindowList.ItemsSource = _view.View;
        Loaded += (_, _) =>
        {
            RefreshWindows();
            AutoStartFromArgs();
        };
        Activated += (_, _) => RefreshWindows();
    }

    private void AutoStartFromArgs()
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "--pip");
        if (i < 0 || i + 1 >= args.Length) return;
        string target = args[i + 1];
        var entry = _windows.FirstOrDefault(w =>
            w.ProcessName.Equals(target, StringComparison.OrdinalIgnoreCase) ||
            w.Title.Contains(target, StringComparison.OrdinalIgnoreCase));
        if (entry != null)
            CreatePip(entry);
    }

    private void RefreshWindows()
    {
        var selected = (WindowList.SelectedItem as WindowEntry)?.Hwnd;
        _windows.Clear();
        foreach (var w in WindowEnumerator.GetOpenWindows())
        {
            w.PipActive = HasAnyPip(w.Hwnd);
            _windows.Add(w);
        }
        _view.View.Refresh();
        if (selected is { } hwnd)
        {
            var match = _windows.FirstOrDefault(w => w.Hwnd == hwnd);
            if (match != null) WindowList.SelectedItem = match;
        }
        EmptyText.Visibility = _windows.Any(Matches) ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool Matches(WindowEntry w) =>
        _filter.Length == 0 ||
        w.Title.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
        w.ProcessName.Contains(_filter, StringComparison.OrdinalIgnoreCase);

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _filter = SearchBox.Text.Trim();
        _view.View.Refresh();
        EmptyText.Visibility = _windows.Any(Matches) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshWindows();

    private void CreateArea_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not WindowEntry entry) return;

        if (NativeMethods.IsIconic(entry.Hwnd))
            NativeMethods.ShowWindow(entry.Hwnd, NativeMethods.SW_RESTORE);
        NativeMethods.SetForegroundWindow(entry.Hwnd);

        // Hide existing PiPs so they don't appear in the selection overlay.
        var hiddenPips = _pips.Values.Concat(_regionPips.Values).Where(p => p.IsVisible).ToList();
        foreach (var pip in hiddenPips)
            pip.Hide();

        // Continue selection exactly when minimize completes (event-driven, no hardcoded delay).
        void OnMinimized(object? s, EventArgs ea)
        {
            if (WindowState != WindowState.Minimized) return;
            StateChanged -= OnMinimized;
            RunSelection(entry, hiddenPips);
        }
        StateChanged += OnMinimized;
        WindowState = WindowState.Minimized;
    }

    private void RunSelection(WindowEntry entry, List<PipWindow> hiddenPips)
    {
        Rect? selected = null;
        var bounds = GetWindowBounds(entry.Hwnd);
        if (bounds.Width >= 48 && bounds.Height >= 48)
        {
            var selector = new RegionSelectWindow(bounds) { Owner = this };
            selector.ShowDialog();
            selected = selector.SelectedRegion;
        }

        WindowState = WindowState.Normal;
        Activate();
        foreach (var pip in hiddenPips)
            pip.Show();

        if (selected is not { } r) return;

        var crop = new Int32Rect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
        string key = $"{entry.Hwnd}:{crop.X}:{crop.Y}:{crop.Width}:{crop.Height}";
        if (_regionPips.TryGetValue(key, out var existing))
        {
            existing.Activate();
            return;
        }

        var newPip = new PipWindow(entry, crop, _pips.Count + _regionPips.Count);
        _regionPips[key] = newPip;
        SyncPipState(entry.Hwnd);
        newPip.Closed += (_, _) =>
        {
            _regionPips.Remove(key);
            SyncPipState(entry.Hwnd);
        };
        newPip.Show();
    }

    private static Rect GetWindowBounds(IntPtr hwnd)
    {
        if (NativeMethods.DwmGetWindowAttributeRect(hwnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out var r, System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.RECT>()) == 0
            && r.Right > r.Left && r.Bottom > r.Top)
            return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

        NativeMethods.GetWindowRect(hwnd, out var g);
        return new Rect(g.Left, g.Top, g.Right - g.Left, g.Bottom - g.Top);
    }

    private void CreatePip_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is WindowEntry entry)
            CreatePip(entry);
    }

    private void WindowList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WindowList.SelectedItem is WindowEntry entry)
            CreatePip(entry);
    }

    private void CreatePip(WindowEntry entry)
    {
        if (_pips.TryGetValue(entry.Hwnd, out var existing))
        {
            existing.Activate();
            return;
        }

        var region = _regionPips.FirstOrDefault(kv => kv.Key.StartsWith($"{entry.Hwnd}:")).Value;
        if (region != null)
        {
            region.Activate();
            return;
        }

        PipWindow pip;
        try
        {
            pip = new PipWindow(entry, _pips.Count);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Cannot create PiP", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _pips[entry.Hwnd] = pip;
        SyncPipState(entry.Hwnd);
        pip.Closed += (_, _) =>
        {
            _pips.Remove(entry.Hwnd);
            SyncPipState(entry.Hwnd);
        };
        pip.Show();
    }

    private bool HasAnyPip(IntPtr hwnd) =>
        _pips.ContainsKey(hwnd) || _regionPips.Keys.Any(k => k.StartsWith($"{hwnd}:"));

    private void SyncPipState(IntPtr hwnd)
    {
        var entry = _windows.FirstOrDefault(w => w.Hwnd == hwnd);
        if (entry != null) entry.PipActive = HasAnyPip(hwnd);
    }
}