using System.Runtime.InteropServices;
using Microsoft.Win32;
using Prostir.Interop;

namespace Prostir.Shell;

/// <summary>One real file, folder or shortcut in a space's Desktop folder, as the UI sees it.</summary>
public sealed record DesktopItem(
    string Name,      // file name on disk: the item's identity within the folder
    string Label,     // Shell display name (respects "hide extensions", .lnk/.url without suffix, localized names)
    string Kind,      // folder | shortcut | file
    string TypeName,  // e.g. "Text Document"
    long Size,
    long Modified,    // Unix milliseconds
    long Stamp);      // changes when the file changes, used to refresh its icon

internal static class ShellItems
{
    /// <summary>Lists a folder the way Explorer's desktop would. Safe to call off the UI thread.</summary>
    public static List<DesktopItem> List(string folder)
    {
        var result = new List<DesktopItem>();
        if (!Directory.Exists(folder)) return result;

        var (showHidden, showSystem) = ExplorerVisibility();
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            try
            {
                var attrs = entry.Attributes;
                if (entry.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                if (attrs.HasFlag(FileAttributes.Hidden) && !showHidden) continue;
                if (attrs.HasFlag(FileAttributes.System) && attrs.HasFlag(FileAttributes.Hidden) && !showSystem) continue;

                bool isDir = entry is DirectoryInfo;
                string ext = isDir ? "" : entry.Extension.ToLowerInvariant();
                string kind = isDir ? "folder" : ext is ".lnk" or ".url" ? "shortcut" : "file";
                var info = new Shell32.SHFILEINFO();
                Shell32.SHGetFileInfo(entry.FullName, 0, ref info, (uint)Marshal.SizeOf<Shell32.SHFILEINFO>(),
                    Shell32.SHGFI_DISPLAYNAME | Shell32.SHGFI_TYPENAME);
                string label = string.IsNullOrEmpty(info.szDisplayName) ? entry.Name : info.szDisplayName;
                long size = entry is FileInfo f ? f.Length : 0;
                var modified = entry.LastWriteTimeUtc;
                result.Add(new DesktopItem(entry.Name, label, kind, info.szTypeName ?? "", size,
                    new DateTimeOffset(modified).ToUnixTimeMilliseconds(), modified.Ticks ^ size));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Removed or locked while listing; the watcher will bring us back here.
            }
        }
        return result;
    }

    /// <summary>Explorer's "Hidden items" and "Hide protected operating system files" settings.</summary>
    private static (bool hidden, bool system) ExplorerVisibility()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        bool hidden = (key?.GetValue("Hidden") as int?) == 1;
        bool system = (key?.GetValue("ShowSuperHidden") as int?) == 1;
        return (hidden, system);
    }

    /// <summary>Rejects names Windows cannot store or that would escape the folder.</summary>
    public static string ValidateName(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name is "." or ".." || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException("Недопустима назва файлу.");
        string stem = Path.GetFileNameWithoutExtension(name).ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
            throw new InvalidOperationException("Ця назва зарезервована Windows.");
        return name;
    }

    /// <summary>Full path of an item, guaranteed to be directly inside the folder.</summary>
    public static string PathOf(string folder, string name)
    {
        string full = Path.GetFullPath(Path.Combine(folder, name));
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Шлях поза текою простору.");
        return full;
    }

    public static string UniqueName(string folder, string name)
    {
        bool Exists(string n) => File.Exists(Path.Combine(folder, n)) || Directory.Exists(Path.Combine(folder, n));
        if (!Exists(name)) return name;
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            string candidate = $"{stem} ({i}){ext}";
            if (!Exists(candidate)) return candidate;
        }
    }
}
