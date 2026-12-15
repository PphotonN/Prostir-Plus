using System.Collections.Specialized;
using System.Runtime.InteropServices;
using Prostir.Interop;

namespace Prostir.Shell;

/// <summary>
/// File operations done the Windows way: through the Shell, with the system's own progress,
/// confirmation, conflict and Recycle Bin behaviour. Call on the UI thread.
/// </summary>
internal static class ShellOps
{
    public static void Open(string path, IntPtr owner)
    {
        var info = new Shell32.SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<Shell32.SHELLEXECUTEINFO>(),
            fMask = 0x00000400 /* SEE_MASK_NOASYNC */ | 0x00000100 /* SEE_MASK_FLAG_LOG_USAGE */,
            hwnd = owner,
            lpFile = path,
            lpDirectory = Path.GetDirectoryName(path),
            nShow = 1,
        };
        if (!Shell32.ShellExecuteEx(ref info))
        {
            int error = Marshal.GetLastWin32Error();
            if (error != 1223 /* cancelled by the user */)
                throw new System.ComponentModel.Win32Exception(error);
        }
    }

    public static void Properties(string path, IntPtr owner)
    {
        var info = new Shell32.SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<Shell32.SHELLEXECUTEINFO>(),
            fMask = 0x0000000C /* SEE_MASK_INVOKEIDLIST */,
            hwnd = owner,
            lpVerb = "properties",
            lpFile = path,
            nShow = 1,
        };
        Shell32.ShellExecuteEx(ref info);
    }

    /// <summary>
    /// Recycle Bin by default, without a question, like the Windows desktop (Windows also skips the
    /// legacy "delete shortcut / uninstall the program" prompt this way); it warns only when a file
    /// can't go to the Recycle Bin. Permanent delete (Shift) asks through the standard dialog.
    /// </summary>
    public static bool Delete(IEnumerable<string> paths, bool permanent, IntPtr owner)
    {
        var op = new Shell32.SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = Shell32.FO_DELETE,
            pFrom = DoubleNullList(paths),
            fFlags = permanent ? (ushort)0 : (ushort)(Shell32.FOF_ALLOWUNDO | Shell32.FOF_NOCONFIRMATION | Shell32.FOF_WANTNUKEWARNING),
        };
        return Shell32.SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    /// <summary>Copies or moves files into a folder with the system progress and conflict dialogs.</summary>
    public static bool Transfer(IEnumerable<string> sources, string targetFolder, bool move, IntPtr owner)
    {
        var list = sources.ToList();
        bool sameFolder = list.All(p => string.Equals(Path.GetDirectoryName(p), targetFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (move && sameFolder) return true; // nothing to do
        var op = new Shell32.SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = move ? Shell32.FO_MOVE : Shell32.FO_COPY,
            pFrom = DoubleNullList(list),
            pTo = targetFolder + "\0\0",
            fFlags = (ushort)(Shell32.FOF_ALLOWUNDO | (sameFolder ? Shell32.FOF_RENAMEONCOLLISION : 0)),
        };
        return Shell32.SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
    }

    public static string Rename(string folder, string oldName, string newName)
    {
        newName = ShellItems.ValidateName(newName);
        string from = ShellItems.PathOf(folder, oldName), to = ShellItems.PathOf(folder, newName);
        if (string.Equals(from, to, StringComparison.Ordinal)) return oldName;
        bool caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(to) || Directory.Exists(to)))
            throw new InvalidOperationException($"«{newName}» вже існує.");
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
        return newName;
    }

    public static string NewFolder(string folder, string baseName)
    {
        string name = ShellItems.UniqueName(folder, baseName);
        Directory.CreateDirectory(Path.Combine(folder, name));
        return name;
    }

    // ---- clipboard ---------------------------------------------------------------------------

    private const string PreferredDropEffect = "Preferred DropEffect";

    public static void SetClipboard(IEnumerable<string> paths, bool cut)
    {
        var files = new StringCollection();
        files.AddRange(paths.ToArray());
        var data = new DataObject();
        data.SetFileDropList(files);
        data.SetData(PreferredDropEffect, new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
        Clipboard.SetDataObject(data, copy: true);
    }

    public static bool CanPaste() => Clipboard.ContainsFileDropList();

    /// <summary>Pastes files from the clipboard into the folder. Returns the names that appeared.</summary>
    public static bool Paste(string folder, IntPtr owner)
    {
        if (!Clipboard.ContainsFileDropList()) return false;
        var files = Clipboard.GetFileDropList().Cast<string>().ToList();
        bool move = false;
        if (Clipboard.GetData(PreferredDropEffect) is MemoryStream effect && effect.Length >= 4)
        {
            var buffer = new byte[4];
            effect.Read(buffer, 0, 4);
            move = (BitConverter.ToInt32(buffer) & 2) != 0;
        }
        bool ok = Transfer(files, folder, move, owner);
        if (ok && move) Clipboard.Clear();
        return ok;
    }

    private static string DoubleNullList(IEnumerable<string> paths) => string.Join("\0", paths) + "\0\0";
}
