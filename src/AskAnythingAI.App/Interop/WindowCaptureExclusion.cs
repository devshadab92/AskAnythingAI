using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace AskAnythingAI.App.Interop;

/// <summary>
/// Wraps SetWindowDisplayAffinity so a window can be excluded from screen
/// captures/screen-shares (Windows 10 2004+ / Windows 11). This affects the
/// OS-level capture APIs that Zoom/Teams/etc. use for "share screen" - it
/// does not affect what's visible to someone looking at the physical monitor.
/// </summary>
public static class WindowCaptureExclusion
{
    private const int WDA_NONE = 0x00000000;
    private const int WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    /// <returns>false if the OS version doesn't support the API - caller should handle gracefully.</returns>
    public static bool TryExcludeFromCapture(System.Windows.Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        return SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
    }

    public static bool TryIncludeInCapture(System.Windows.Window window)
    {
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        return SetWindowDisplayAffinity(hwnd, WDA_NONE);
    }
}
