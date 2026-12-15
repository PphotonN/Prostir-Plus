using System.Runtime.InteropServices;

namespace Prostir.Desktop;

/// <summary>
/// An invisible window of Prostir+'s own, laid over the page while something is dragged onto it.
///
/// The page is drawn by the WebView2 browser process, and OLE does not look past that process's
/// windows for a drop target: a drag from Explorer, 7-Zip or any other program never reaches the
/// desktop window's registered target. When the page reports that a drag has come in, this child
/// window (1/255 opaque, so it can be hit but is not seen) covers the page; OLE then finds it and
/// walks up to the desktop window's target, which hands the drop to the Shell.
/// </summary>
internal sealed class DropCatcher : NativeWindow, IDisposable
{
    private const int WS_CHILD = 0x40000000, WS_CLIPSIBLINGS = 0x04000000;
    private const int WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_NCHITTEST = 0x84, WM_MOUSEACTIVATE = 0x21, WM_SETCURSOR = 0x20;

    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);

    private readonly Control owner;
    public bool Shown { get; private set; }
    public DateTime ShownAt { get; private set; }

    public DropCatcher(Control owner) => this.owner = owner;

    public void Show()
    {
        if (owner.IsDisposed) return;
        var size = owner.ClientSize;
        if (Handle == IntPtr.Zero)
        {
            CreateHandle(new CreateParams
            {
                Parent = owner.Handle,
                Style = WS_CHILD | WS_CLIPSIBLINGS,
                ExStyle = WS_EX_LAYERED | WS_EX_NOACTIVATE,
                Width = size.Width,
                Height = size.Height,
            });
            SetLayeredWindowAttributes(Handle, 0, 1, 2 /* LWA_ALPHA */);
        }
        // Above the WebView, without taking the focus.
        SetWindowPos(Handle, IntPtr.Zero /* HWND_TOP */, 0, 0, size.Width, size.Height, 0x0010 | 0x0040 /* NOACTIVATE | SHOWWINDOW */);
        if (!Shown) ShownAt = DateTime.UtcNow;
        Shown = true;
    }

    public void Hide()
    {
        if (!Shown) return;
        Shown = false;
        if (Handle != IntPtr.Zero) ShowWindow(Handle, 0 /* SW_HIDE */);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_NCHITTEST: m.Result = 1; return; // HTCLIENT: OLE and the mouse find this window
            case WM_MOUSEACTIVATE: m.Result = 3; return; // MA_NOACTIVATE
            case WM_SETCURSOR: return; // keep the drag cursor
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
