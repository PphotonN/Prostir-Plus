using System.Runtime.InteropServices;
using Prostir.Interop;

namespace Prostir.Shell;

/// <summary>
/// A bound Shell folder plus the item IDs parsed for it. Gives access to the Shell's own UI
/// objects (drop targets, data objects, menus) so Prostir+ behaves exactly like Explorer.
/// </summary>
internal sealed class ShellBinding : IDisposable
{
    private readonly List<IntPtr> pidls = new();
    private IShellFolder? desktop;

    public IShellFolder Folder { get; }

    private ShellBinding(IShellFolder desktop, IShellFolder folder)
    {
        this.desktop = desktop;
        Folder = folder;
    }

    public static ShellBinding Open(string folderPath)
    {
        Check(Shell32.SHGetDesktopFolder(out var desktopPtr));
        var desktop = (IShellFolder)Take(desktopPtr);
        try
        {
            Check(Shell32.SHParseDisplayName(folderPath, IntPtr.Zero, out var folderPidl, 0, IntPtr.Zero));
            var iid = typeof(IShellFolder).GUID;
            int hr = desktop.BindToObject(folderPidl, IntPtr.Zero, ref iid, out var folderPtr);
            Marshal.FreeCoTaskMem(folderPidl);
            Check(hr);
            return new ShellBinding(desktop, (IShellFolder)Take(folderPtr));
        }
        catch
        {
            Marshal.ReleaseComObject(desktop);
            throw;
        }
    }

    /// <summary>Relative IDs of items inside this folder (valid until Dispose).</summary>
    public IntPtr[] Children(IEnumerable<string> fullPaths)
    {
        var result = new List<IntPtr>();
        foreach (var path in fullPaths)
        {
            Check(Shell32.SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, IntPtr.Zero));
            pidls.Add(pidl);
            result.Add(Shell32.ILFindLastID(pidl));
        }
        return result.ToArray();
    }

    public T? UIObject<T>(IntPtr owner, IntPtr[] children) where T : class
    {
        var iid = typeof(T).GUID;
        return Folder.GetUIObjectOf(owner, (uint)children.Length, children, ref iid, IntPtr.Zero, out var ptr) >= 0 && ptr != IntPtr.Zero
            ? (T)Take(ptr) : null;
    }

    public T? ViewObject<T>(IntPtr owner) where T : class
    {
        var iid = typeof(T).GUID;
        return Folder.CreateViewObject(owner, ref iid, out var ptr) >= 0 && ptr != IntPtr.Zero ? (T)Take(ptr) : null;
    }

    private static object Take(IntPtr unknown)
    {
        try { return Marshal.GetObjectForIUnknown(unknown); }
        finally { Marshal.Release(unknown); }
    }

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    public void Dispose()
    {
        foreach (var p in pidls) Marshal.FreeCoTaskMem(p);
        pidls.Clear();
        Marshal.ReleaseComObject(Folder);
        if (desktop != null) Marshal.ReleaseComObject(desktop);
        desktop = null;
    }
}
