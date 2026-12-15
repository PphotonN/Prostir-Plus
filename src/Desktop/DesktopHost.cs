using Prostir.Interop;

namespace Prostir.Desktop;

/// <summary>
/// Places Prostir+ windows inside the Explorer desktop. Explorer's own desktop window
/// (Progman or a WorkerW, whichever hosts SHELLDLL_DefView) becomes the parent, so our surface
/// sits exactly where the desktop icons are: below every application window, above the wallpaper.
/// Explorer and its files are never modified; detaching (or exiting, or crashing) shows the
/// original desktop again because it was only covered.
/// </summary>
internal static class DesktopHost
{
    /// <summary>The top-level window that contains the desktop's SHELLDLL_DefView, or zero.</summary>
    public static IntPtr FindShellHost()
    {
        IntPtr found = IntPtr.Zero;
        Win32.EnumWindows((hwnd, _) =>
        {
            if (Win32.FindWindowEx(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static bool Attach(Form form, IntPtr host, Rectangle screenArea)
    {
        if (host == IntPtr.Zero || !Win32.IsWindow(host)) return false;
        IntPtr hwnd = form.Handle;

        int style = Win32.GetWindowLong(hwnd, Win32.GWL_STYLE);
        Win32.SetWindowLong(hwnd, Win32.GWL_STYLE, (style & ~Win32.WS_POPUP) | Win32.WS_CHILD);
        Win32.SetWindowLong(hwnd, Win32.GWL_EXSTYLE, Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE) & ~Win32.WS_EX_APPWINDOW);

        Win32.SetParent(hwnd, host);
        if (Win32.GetParent(hwnd) != host) return false;

        Reposition(form, host, screenArea);
        return true;
    }

    public static void Reposition(Form form, IntPtr host, Rectangle screenArea)
    {
        var topLeft = screenArea.Location;
        Win32.ScreenToClient(host, ref topLeft);
        Win32.SetWindowPos(form.Handle, IntPtr.Zero /* HWND_TOP within the shell host */, topLeft.X, topLeft.Y,
            screenArea.Width, screenArea.Height, Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED | Win32.SWP_SHOWWINDOW);
    }

    /// <summary>
    /// The window covers <paramref name="screenArea"/>. It stops doing so when Explorer resizes the
    /// desktop after a monitor is connected or removed (the desktop's origin is the top-left of all
    /// monitors, so a monitor added above or to the left shifts every child window onto it).
    /// </summary>
    public static bool IsPlaced(Form form, Rectangle screenArea) =>
        !form.IsDisposed && Win32.GetWindowRect(form.Handle, out var r)
        && r.Left == screenArea.Left && r.Top == screenArea.Top
        && r.Right == screenArea.Right && r.Bottom == screenArea.Bottom;

    public static void Hide(Form form)
    {
        if (!form.IsDisposed && form.IsHandleCreated) Win32.ShowWindow(form.Handle, 0 /* SW_HIDE */);
    }

    public static bool IsAttached(Form form, IntPtr host) =>
        host != IntPtr.Zero && Win32.IsWindow(host) && !form.IsDisposed && Win32.GetParent(form.Handle) == host;
}
