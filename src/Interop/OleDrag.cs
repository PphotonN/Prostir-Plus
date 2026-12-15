using System.Runtime.InteropServices;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using FORMATETC = System.Runtime.InteropServices.ComTypes.FORMATETC;
using STGMEDIUM = System.Runtime.InteropServices.ComTypes.STGMEDIUM;

namespace Prostir.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct POINTL { public int X, Y; }

/// <summary>OLE IDropTarget: implemented by Prostir+ and also obtained from the Shell for folders.</summary>
[ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDropTarget
{
    [PreserveSig] int DragEnter([MarshalAs(UnmanagedType.Interface)] ComDataObject data, uint keys, POINTL point, ref uint effect);
    [PreserveSig] int DragOver(uint keys, POINTL point, ref uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] ComDataObject data, uint keys, POINTL point, ref uint effect);
}

/// <summary>Draws the Shell's drag image (file icons and count) over a window that is not Explorer.</summary>
[ComImport, Guid("4657278B-411B-11D2-839A-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDropTargetHelper
{
    [PreserveSig] int DragEnter(IntPtr hwnd, [MarshalAs(UnmanagedType.Interface)] ComDataObject data, ref Point point, uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int DragOver(ref Point point, uint effect);
    [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] ComDataObject data, ref Point point, uint effect);
    [PreserveSig] int Show([MarshalAs(UnmanagedType.Bool)] bool show);
}

[ComImport, Guid("4657278A-411B-11D2-839A-00C04FD918D0")]
internal class DragDropHelper { }

internal static class Ole
{
    public const uint DROPEFFECT_NONE = 0, DROPEFFECT_COPY = 1, DROPEFFECT_MOVE = 2, DROPEFFECT_LINK = 4;
    public const uint MK_LBUTTON = 1, MK_RBUTTON = 2, MK_SHIFT = 4, MK_CONTROL = 8, MK_ALT = 0x20;
    private const short CF_HDROP = 15;

    [DllImport("ole32.dll")] public static extern int RegisterDragDrop(IntPtr hwnd, [MarshalAs(UnmanagedType.Interface)] IDropTarget target);
    [DllImport("ole32.dll")] public static extern int RevokeDragDrop(IntPtr hwnd);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr drop, uint index, char[]? file, uint size);

    /// <summary>Starts a Shell drag (with drag images) and returns the effect the target chose.</summary>
    [DllImport("shell32.dll")]
    public static extern int SHDoDragDrop(IntPtr hwnd, [MarshalAs(UnmanagedType.Interface)] ComDataObject data, IntPtr dropSource, uint okEffects, out uint effect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatName(uint format, char[] name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr handle);

    /// <summary>The formats a data object offers, by name: written to the log when a drop is refused.</summary>
    public static List<string> Formats(ComDataObject data)
    {
        var names = new List<string>();
        try
        {
            var e = data.EnumFormatEtc(System.Runtime.InteropServices.ComTypes.DATADIR.DATADIR_GET);
            var one = new FORMATETC[1];
            var fetched = new int[1];
            while (e.Next(1, one, fetched) == 0 && fetched[0] == 1 && names.Count < 40)
            {
                uint cf = (ushort)one[0].cfFormat;
                string name = cf switch { 1 => "TEXT", 13 => "UNICODETEXT", 15 => "HDROP", 2 => "BITMAP", 8 => "DIB", 17 => "DIBV5", _ => "" };
                if (name.Length == 0)
                {
                    var buffer = new char[128];
                    int n = GetClipboardFormatName(cf, buffer, buffer.Length);
                    name = n > 0 ? new string(buffer, 0, n) : "#" + cf;
                }
                names.Add($"{name}/{(int)one[0].tymed}{(one[0].lindex != -1 ? "@" + one[0].lindex : "")}");
            }
        }
        catch (Exception ex) { names.Add("(" + ex.GetType().Name + ")"); }
        return names;
    }

    private static FORMATETC Format(string name, System.Runtime.InteropServices.ComTypes.TYMED tymed, int index = -1) => new()
    {
        cfFormat = unchecked((short)RegisterClipboardFormat(name)),
        dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT,
        lindex = index,
        tymed = tymed,
    };

    /// <summary>One file or folder a program offers without a path of its own (an item inside a ZIP, a mail attachment).</summary>
    public sealed record VirtualFile(string Name, bool Folder);

    /// <summary>The items of FileGroupDescriptorW, or null when the data object has none.</summary>
    public static List<VirtualFile>? VirtualFiles(ComDataObject data)
    {
        var format = Format("FileGroupDescriptorW", System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL);
        try
        {
            if (data.QueryGetData(ref format) != 0) return null;
            data.GetData(ref format, out var medium);
            try
            {
                IntPtr p = GlobalLock(medium.unionmember);
                try
                {
                    // FILEGROUPDESCRIPTORW: UINT count, then FILEDESCRIPTORW[count] of 592 bytes each;
                    // dwFlags at 0, dwFileAttributes at 32, cFileName (260 WCHAR) at 72.
                    int count = Marshal.ReadInt32(p);
                    long size = (long)GlobalSize(medium.unionmember);
                    var list = new List<VirtualFile>();
                    for (int i = 0; i < count && 4 + (i + 1) * 592L <= size; i++)
                    {
                        IntPtr d = p + 4 + i * 592;
                        uint flags = (uint)Marshal.ReadInt32(d);
                        uint attributes = (uint)Marshal.ReadInt32(d + 32);
                        string name = Marshal.PtrToStringUni(d + 72) ?? "";
                        bool folder = (flags & 0x4 /* FD_ATTRIBUTES */) != 0 && (attributes & 0x10 /* DIRECTORY */) != 0;
                        list.Add(new VirtualFile(name, folder));
                    }
                    return list;
                }
                finally { GlobalUnlock(medium.unionmember); }
            }
            finally { ReleaseStgMedium(ref medium); }
        }
        catch { return null; }
    }

    /// <summary>
    /// Writes the virtual items into <paramref name="folder"/> (keeping their relative folders) and
    /// returns the top-level names created. An existing name gets " (2)", " (3)"… like Explorer.
    /// </summary>
    public static List<string> SaveVirtualFiles(ComDataObject data, List<VirtualFile> files, string folder)
    {
        var top = new List<string>();
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // top-level renames
        for (int i = 0; i < files.Count; i++)
        {
            var parts = files[i].Name.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Any(x => x is "." or ".." || x.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) continue;
            if (!renamed.TryGetValue(parts[0], out var first))
            {
                first = Unique(folder, parts[0]);
                renamed[parts[0]] = first;
                top.Add(first);
            }
            parts[0] = first;
            string target = Path.Combine([folder, .. parts]);
            if (files[i].Folder) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var format = Format("FileContents", System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM | System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL, i);
            data.GetData(ref format, out var medium);
            try
            {
                using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                if (medium.tymed == System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ISTREAM)
                {
                    var stream = (System.Runtime.InteropServices.ComTypes.IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
                    var buffer = new byte[1 << 16];
                    IntPtr read = Marshal.AllocHGlobal(4);
                    try
                    {
                        while (true)
                        {
                            stream.Read(buffer, buffer.Length, read);
                            int n = Marshal.ReadInt32(read);
                            if (n <= 0) break;
                            output.Write(buffer, 0, n);
                        }
                    }
                    finally { Marshal.FreeHGlobal(read); Marshal.ReleaseComObject(stream); }
                }
                else if (medium.tymed == System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL)
                {
                    IntPtr p = GlobalLock(medium.unionmember);
                    try
                    {
                        var bytes = new byte[(int)GlobalSize(medium.unionmember)];
                        Marshal.Copy(p, bytes, 0, bytes.Length);
                        output.Write(bytes);
                    }
                    finally { GlobalUnlock(medium.unionmember); }
                }
            }
            finally { ReleaseStgMedium(ref medium); }
        }
        return top;
    }

    private static string Unique(string folder, string name)
    {
        if (!File.Exists(Path.Combine(folder, name)) && !Directory.Exists(Path.Combine(folder, name))) return name;
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        if (Directory.Exists(Path.Combine(folder, name))) { stem = name; ext = ""; }
        for (int n = 2; ; n++)
        {
            string candidate = $"{stem} ({n}){ext}";
            if (!File.Exists(Path.Combine(folder, candidate)) && !Directory.Exists(Path.Combine(folder, candidate))) return candidate;
        }
    }

    /// <summary>File system paths in a data object (CF_HDROP), or null for virtual items (ZIP, mail attachments).</summary>
    public static string[]? Paths(ComDataObject data)
    {
        var format = new FORMATETC
        {
            cfFormat = CF_HDROP,
            dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT,
            lindex = -1,
            tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL,
        };
        try
        {
            if (data.QueryGetData(ref format) != 0) return null;
            data.GetData(ref format, out var medium);
            try
            {
                uint count = DragQueryFile(medium.unionmember, 0xFFFFFFFF, null, 0);
                var paths = new string[count];
                for (uint i = 0; i < count; i++)
                {
                    uint length = DragQueryFile(medium.unionmember, i, null, 0);
                    var buffer = new char[length + 1];
                    DragQueryFile(medium.unionmember, i, buffer, length + 1);
                    paths[i] = new string(buffer, 0, (int)length);
                }
                return paths;
            }
            finally { ReleaseStgMedium(ref medium); }
        }
        catch { return null; }
    }
}
