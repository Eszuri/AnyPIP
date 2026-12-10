using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AnyPip.Native;

namespace AnyPip;

public sealed record AppInfo(string Key, string Name, BitmapSource? Icon);

public static class AppInfoProvider
{
    private static readonly Dictionary<uint, AppInfo> _appCache = new();
    private static readonly Dictionary<string, BitmapSource?> _iconCache = new(StringComparer.OrdinalIgnoreCase);

    public static AppInfo Resolve(uint pid)
    {
        lock (_appCache)
        {
            if (_appCache.TryGetValue(pid, out var cached))
                return cached;

            string? exePath = GetProcessImagePath(pid);
            string name;
            try { name = Process.GetProcessById((int)pid).ProcessName; }
            catch { name = "?"; }

            var info = new AppInfo(
                Key: exePath ?? name,
                Name: name,
                Icon: exePath != null ? GetExeIcon(exePath) : null);
            _appCache[pid] = info;
            return info;
        }
    }

    private static string? GetProcessImagePath(uint pid)
    {
        IntPtr handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return NativeMethods.QueryFullProcessImageNameW(handle, 0, sb, ref size)
                ? sb.ToString()
                : null;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    private static BitmapSource? GetExeIcon(string exePath)
    {
        lock (_iconCache)
        {
            if (_iconCache.TryGetValue(exePath, out var cached))
                return cached;

            BitmapSource? icon = null;
            var shfi = new NativeMethods.SHFILEINFOW();
            IntPtr result = NativeMethods.SHGetFileInfoW(
                exePath, 0, ref shfi, (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.SHFILEINFOW>(),
                NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON);
            if (result != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
            {
                try
                {
                    var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                        shfi.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                    source.Freeze();
                    icon = source;
                }
                catch { }
                finally
                {
                    NativeMethods.DestroyIcon(shfi.hIcon);
                }
            }
            _iconCache[exePath] = icon;
            return icon;
        }
    }
}