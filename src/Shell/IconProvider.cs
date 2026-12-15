using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Prostir.Interop;

namespace Prostir.Shell;

/// <summary>
/// Renders the real Windows Shell image of a file — its icon, or a thumbnail for pictures and
/// videos, with overlays like the shortcut arrow — as PNG. Results are cached (bounded LRU) and
/// keyed by path, size and modification time, so a changed file gets a fresh image.
/// </summary>
internal sealed class IconProvider : IDisposable
{
    private const int CacheLimit = 600;
    private readonly StaWorker worker = new("Prostir+ icons");
    private readonly object gate = new();
    private readonly Dictionary<string, LinkedListNode<(string key, byte[] png)>> index = new();
    private readonly LinkedList<(string key, byte[] png)> lru = new();

    public Task<byte[]?> GetPngAsync(string path, int size)
    {
        size = Math.Clamp(size, 16, 256);
        long stamp;
        try { stamp = File.GetLastWriteTimeUtc(path).Ticks; }
        catch { return Task.FromResult<byte[]?>(null); }

        string key = $"{path}|{size}|{stamp}";
        lock (gate)
        {
            if (index.TryGetValue(key, out var hit))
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
                    if (!index.ContainsKey(key))
                    {
                        index[key] = lru.AddFirst((key, png));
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

    private static byte[]? Render(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        object? item = null;
        IntPtr hbitmap = IntPtr.Zero;
        try
        {
            Shell32.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
            var factory = (IShellItemImageFactory)item;
            const int SIIGBF_BIGGERSIZEOK = 0x1;
            if (factory.GetImage(new NativeSize { cx = size, cy = size }, SIIGBF_BIGGERSIZEOK, out hbitmap) < 0 || hbitmap == IntPtr.Zero)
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
