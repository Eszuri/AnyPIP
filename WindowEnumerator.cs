using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Media.Imaging;
using AnyPip.Native;

namespace AnyPip;

public sealed record WindowEntry(
    IntPtr Hwnd, string Title, string ProcessName,
    string AppKey, string AppName, BitmapSource? Icon) : INotifyPropertyChanged
{
    private bool _pipActive;

    public bool PipActive
    {
        get => _pipActive;
        set
        {
            if (_pipActive == value) return;
            _pipActive = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanCreate));
            OnPropertyChanged(nameof(PipButtonText));
            OnPropertyChanged(nameof(AreaButtonText));
        }
    }

    public bool CanCreate => !_pipActive;
    public string PipButtonText => _pipActive ? "In use" : "PiP";
    public string AreaButtonText => _pipActive ? "In use" : "Area";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class WindowEnumerator
{
    public static List<WindowEntry> GetOpenWindows()
    {
        var result = new List<WindowEntry>();
        uint ownPid = (uint)Environment.ProcessId;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;

            int len = NativeMethods.GetWindowTextLengthW(hwnd);
            if (len == 0) return true;

            var sb = new StringBuilder(len + 1);
            NativeMethods.GetWindowTextW(hwnd, sb, sb.Capacity);
            string title = sb.ToString();
            if (string.IsNullOrWhiteSpace(title) || title == "Program Manager") return true;

            long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0) return true;

            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, 4) == 0
                && cloaked != 0) return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == ownPid) return true;

            var app = AppInfoProvider.Resolve(pid);
            result.Add(new WindowEntry(hwnd, title, app.Name, app.Key, app.Name, app.Icon));
            return true;
        }, IntPtr.Zero);

        return result;
    }
}