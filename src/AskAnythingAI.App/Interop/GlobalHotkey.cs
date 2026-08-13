using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace AskAnythingAI.App.Interop;

/// <summary>
/// Registers a system-wide hotkey (works even when another app has focus, e.g.
/// the video-call window) using the standard Win32 RegisterHotKey API.
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int WM_HOTKEY = 0x0312;

    private readonly int _id;
    private readonly HwndSource _source;
    private readonly Action _onPressed;
    private bool _disposed;

    /// <param name="id">Must be unique per window if you register more than one hotkey.</param>
    public GlobalHotkey(Window window, int id, ModifierKeys modifiers, Key key, Action onPressed)
    {
        _id = id;
        _onPressed = onPressed;

        var helper = new WindowInteropHelper(window);
        _source = HwndSource.FromHwnd(helper.EnsureHandle())
            ?? throw new InvalidOperationException("Window handle not ready - register after SourceInitialized.");

        _source.AddHook(HwndHook);

        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        // System.Windows.Input.ModifierKeys bit values (Alt=1, Control=2, Shift=4, Windows=8)
        // line up exactly with the Win32 MOD_* constants, so this cast is safe.
        var mod = (uint)modifiers;

        if (!RegisterHotKey(helper.Handle, _id, mod, vk))
        {
            // Most likely cause: another app already owns this combo. Fail soft -
            // the in-app "Answer" button still works either way.
        }
    }

    private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == _id)
        {
            _onPressed();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _source.RemoveHook(HwndHook);
        UnregisterHotKey(_source.Handle, _id);
    }
}
