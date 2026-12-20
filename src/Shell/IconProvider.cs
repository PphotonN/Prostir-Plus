using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Prostir.Interop;

namespace Prostir.Shell;

/// <summary>
/// Renders the real Windows Shell image of a file — its icon, or a thumbnail for pictures and
/// videos, with overlays like the shortcut arrow — as PNG. Results are cached (bounded LRU) and
/// keyed by path, size and modification time, so a changed file gets a fresh image. Entries also
/// expire after a few minutes: a picture can change while its file does not (a shortcut's app
/// is updated, Windows refreshes its own icon cache).
/// </summary>
internal sealed class IconProvider : IDisposable
{
    private const int CacheLimit = 600;
    private static readonly TimeSpan CacheLife = TimeSpan.FromMinutes(5);
    private readonly StaWorker worker = new("Prostir+ icons");
    private readonly object gate = new();
    private readonly Dictionary<string, LinkedListNode<(string key, byte[] png, DateTime made)>> index = new();
    private readonly LinkedList<(string key, byte[] png, DateTime made)> lru = new();

    public Task<byte[]?> GetPngAsync(string path, int size)
    {
        size = Math.Clamp(size, 16, 256);
        long stamp;
        try { stamp = File.GetLastWriteTimeUtc(path).Ticks; }
        catch { return Task.FromResult<byte[]?>(null); }

        string key = $"{path}|{size}|{stamp}";
        lock (gate)
        {
            if (index.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.Value.made > CacheLife)
            {
                lru.Remove(hit);
                index.Remove(key);
            }
            else if (hit != null)
            {
                lru.Remove(hit);
                lru.AddFirst(hit);
                return Task.FromResult<byte[]?>(hit.Value.png);
            }
        }

        return worker.Run(() =>
        {
            byte[]? png = Render(path, size);
            if (png != null)
            {
                lock (gate)
                {
                    if (index.Remove(key, out var old)) lru.Remove(old);
                    {
                        index[key] = lru.AddFirst((key, png, DateTime.UtcNow));
                        while (lru.Count > CacheLimit)
                        {
                            index.Remove(lru.Last!.Value.key);
                            lru.RemoveLast();
                        }
                    }
                }
            }
            return png;
        });
    }

    // Files whose icon lives inside them. Windows serves their icons from its own icon cache, which
    // keeps the old picture when a program is replaced by a new build at the same path; read the
    // icon from the file itself instead.
    private static readonly HashSet<string> OwnIconExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".ico", ".cpl", ".scr" };

    private static byte[]? Render(string path, int size)
    {
        string ext = Path.GetExtension(path);
        if (OwnIconExtensions.Contains(ext) && FromFile(path, 0, size) is { } own) return own;
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) && FromLink(path, size) is { } linked) return linked;
        return FromShell(path, size);
    }

    // ---- Shortcuts --------------------------------------------------------------------------------
    // A shortcut to a Microsoft Store app keeps the folder of the app version it was made for; after
    // the app updates that folder is gone and Windows draws a blank page. Ask the app itself, by its
    // id, instead. A shortcut to a program file gets the icon read from that file (see above).

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLinkObject { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int max, IntPtr findData, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder iconPath, int max, out int index);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr pointer; }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

    private static byte[]? FromLink(string path, int size)
    {
        object? link = null;
        try
        {
            link = new ShellLinkObject();
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(path, 0);

            // System.AppUserModel.ID: set on shortcuts to Store apps.
            var key = new PropertyKey { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
            if (((IPropertyStore)link).GetValue(ref key, out var value) == 0)
            {
                string? appId = value.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.pointer) : null;
                PropVariantClear(ref value);
                if (!string.IsNullOrWhiteSpace(appId)) return FromShell(@"shell:AppsFolder\" + appId, size, scaleUp: true);
            }

            var shellLink = (IShellLinkW)link;
            var text = new System.Text.StringBuilder(1024);
            if (shellLink.GetIconLocation(text, text.Capacity, out int index) == 0 && text.Length > 0)
            {
                string icon = Environment.ExpandEnvironmentVariables(text.ToString());
                if (OwnIconExtensions.Contains(Path.GetExtension(icon)) && File.Exists(icon)) return FromFile(icon, index, size);
                return null;   // some other icon source: let Windows draw it
            }
            text.Clear();
            if (shellLink.GetPath(text, text.Capacity, IntPtr.Zero, 0) == 0 && text.Length > 0)
            {
                string target = text.ToString();
                if (OwnIconExtensions.Contains(Path.GetExtension(target)) && File.Exists(target)) return FromFile(target, 0, size);
            }
            return null;
        }
        catch (Exception ex)
        {
            Core.Log.Error($"Shortcut icon of {Path.GetFileName(path)}", ex);
            return null;
        }
        finally
        {
            if (link != null) Marshal.ReleaseComObject(link);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIcon(string iconFile, int index, uint flags, out IntPtr large, IntPtr small, uint size);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>The file's icon (by index, or by resource id if negative) at this size, read from the file, or null.</summary>
    private static byte[]? FromFile(string path, int index, int size)
    {
        IntPtr hicon = IntPtr.Zero;
        try
        {
            const uint GIL_DONTCACHE = 0x10;
            if (SHDefExtractIcon(path, index, GIL_DONTCACHE, out hicon, IntPtr.Zero, (uint)size) != 0 || hicon == IntPtr.Zero) return null;
            using var icon = Icon.FromHandle(hicon);
            using var bitmap = icon.ToBitmap();
            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            Core.Log.Error($"Own icon of {Path.GetFileName(path)}", ex);
            return null;
        }
        finally
        {
            if (hicon != IntPtr.Zero) DestroyIcon(hicon);
        }
    }

    private static byte[]? FromShell(string path, int size, bool scaleUp = false)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        object? item = null;
        IntPtr hbitmap = IntPtr.Zero;
        try
        {
            Shell32.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
            var factory = (IShellItemImageFactory)item;
            const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_SCALEUP = 0x100;   // apps' logos come small: let Windows scale them
            if (factory.GetImage(new NativeSize { cx = size, cy = size }, SIIGBF_BIGGERSIZEOK | (scaleUp ? SIIGBF_SCALEUP : 0), out hbitmap) < 0 || hbitmap == IntPtr.Zero)
                return null;
            using var bitmap = ToBitmap(hbitmap);
            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            Core.Log.Error($"Icon for {Path.GetFileName(path)}", ex);
            return null;
        }
        finally
        {
            if (hbitmap != IntPtr.Zero) Shell32.DeleteObject(hbitmap);
            if (item != null) Marshal.ReleaseComObject(item);
        }
    }

    // ---- HBITMAP with alpha → Bitmap (Image.FromHbitmap drops the alpha channel) -------------

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr obj, int size, out BITMAP bitmap);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER info, uint usage);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    private static Bitmap ToBitmap(IntPtr hbitmap)
    {
        GetObject(hbitmap, Marshal.SizeOf<BITMAP>(), out var bm);
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h /* top-down */, biPlanes = 1, biBitCount = 32,
        };
        var bits = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try { GetDIBits(dc, hbitmap, 0, (uint)h, bits, ref header, 0); }
        finally { ReleaseDC(IntPtr.Zero, dc); }

        // Thumbnails of photos often come without alpha (all zero): treat them as opaque.
        bool hasAlpha = false;
        for (int i = 3; i < bits.Length; i += 4) if (bits[i] != 0) { hasAlpha = true; break; }
        if (!hasAlpha) for (int i = 3; i < bits.Length; i += 4) bits[i] = 255;

        var bitmap = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(bits, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
        }
        finally { bitmap.UnlockBits(data); }
        return bitmap;
    }

    public void Dispose() => worker.Dispose();
}
