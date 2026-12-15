using System.Runtime.InteropServices;
using Prostir.Interop;

namespace Prostir.Shell;

/// <summary>An entry Prostir+ adds to a native menu.</summary>
public sealed record MenuEntry(string Text, Action? Action = null, bool Checked = false, bool Enabled = true,
    IReadOnlyList<MenuEntry>? Children = null)
{
    public static readonly MenuEntry Separator = new("-");
    public bool IsSeparator => Text == "-";
}

/// <summary>
/// The real Explorer context menu (with 7-Zip, WinRAR and other extensions) for files, or for the
/// empty area of a space's folder, merged with Prostir+'s own entries. Shown as the classic native
/// menu: Windows exposes no supported API for the Windows 11 compact menu.
/// </summary>
internal sealed class ShellContextMenu : NativeWindow
{
    private const uint FirstShellId = 1, LastShellId = 0x5FFF, FirstOwnId = 0x7000;
    private const uint CMF_NORMAL = 0, CMF_EXPLORE = 0x4, CMF_CANRENAME = 0x10, CMF_EXTENDEDVERBS = 0x100;
    private const uint GCS_VERBW = 4;

    // Background verbs Prostir+ replaces with its own items (View/Sort/Refresh are per space, and
    // "Properties" of the internal storage folder would only confuse).
    private static readonly HashSet<string> HiddenBackgroundVerbs = new(StringComparer.OrdinalIgnoreCase)
        { "refresh", "properties", "view", "arrange", "groupby" };

    private object? context;

    /// <summary>Called with the canonical verb (e.g. "rename"); return true when Prostir+ handled it.</summary>
    public Func<string, bool>? VerbHandler { get; set; }

    public static List<string> LastDiagnostics { get; } = new();

    /// <summary>
    /// Prostir+'s own "Delete" for files (to the Recycle Bin). It replaces the shell's item, which some
    /// files don't get, and "Uninstall" of program shortcuts — in Ukrainian both are called "Видалити".
    /// </summary>
    public (string Text, Action Action)? DeleteItem { get; set; }

    public void ShowForItems(IntPtr owner, string folder, IReadOnlyList<string> paths, Point screen, bool extended,
        IReadOnlyList<MenuEntry> extras)
        => Show(owner, folder, paths, screen, extended, Array.Empty<MenuEntry>(), extras);

    public void ShowForBackground(IntPtr owner, string folder, Point screen, bool extended,
        IReadOnlyList<MenuEntry> before, IReadOnlyList<MenuEntry> after)
        => Show(owner, folder, Array.Empty<string>(), screen, extended, before, after);

    private void Show(IntPtr owner, string folder, IReadOnlyList<string> paths, Point screen, bool extended,
        IReadOnlyList<MenuEntry> before, IReadOnlyList<MenuEntry> after)
    {
        var pidls = new List<IntPtr>();
        var ownActions = new List<Action?>();
        IShellFolder? desktop = null, dir = null;
        IntPtr menu = IntPtr.Zero;
        try
        {
            Check(Shell32.SHGetDesktopFolder(out var desktopPtr));
            desktop = Take<IShellFolder>(desktopPtr);
            Check(Shell32.SHParseDisplayName(folder, IntPtr.Zero, out var folderPidl, 0, IntPtr.Zero));
            pidls.Add(folderPidl);
            var folderIid = typeof(IShellFolder).GUID;
            Check(desktop.BindToObject(folderPidl, IntPtr.Zero, ref folderIid, out var dirPtr));
            dir = Take<IShellFolder>(dirPtr);

            var menuIid = typeof(IContextMenu).GUID;
            IntPtr menuPtr;
            if (paths.Count == 0)
            {
                Check(dir.CreateViewObject(owner, ref menuIid, out menuPtr));
            }
            else
            {
                var children = new IntPtr[paths.Count];
                for (int i = 0; i < paths.Count; i++)
                {
                    Check(Shell32.SHParseDisplayName(paths[i], IntPtr.Zero, out var pidl, 0, IntPtr.Zero));
                    pidls.Add(pidl);
                    children[i] = Shell32.ILFindLastID(pidl);
                }
                Check(dir.GetUIObjectOf(owner, (uint)children.Length, children, ref menuIid, IntPtr.Zero, out menuPtr));
            }
            context = Take<object>(menuPtr);
            var cm = (IContextMenu)context;

            menu = Win32.CreatePopupMenu();
            Append(menu, before, ownActions);
            if (before.Count > 0) Win32.AppendMenu(menu, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
            uint shellStart = (uint)Win32.GetMenuItemCount(menu);

            uint flags = (paths.Count > 0 ? CMF_CANRENAME | CMF_EXPLORE : CMF_NORMAL) | (extended ? CMF_EXTENDEDVERBS : 0);
            Check(cm.QueryContextMenu(menu, shellStart, FirstShellId, LastShellId, flags));
            if (paths.Count == 0) RemoveHiddenVerbs(cm, menu, (int)shellStart);
            else if (DeleteItem is { } del) ReplaceDelete(cm, menu, (int)shellStart, del.Text, del.Action, ownActions);

            if (after.Count > 0)
            {
                // On the desktop, Prostir+'s first entry ("Add to desktop") joins Windows' last group ("New").
                if (paths.Count > 0) Win32.AppendMenu(menu, Win32.MF_SEPARATOR, UIntPtr.Zero, null);
                Append(menu, after, ownActions);
            }
            TidySeparators(menu);
            Describe(cm, menu);
            if (Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1")
                Core.Log.Info("Menu: " + string.Join(" | ", LastDiagnostics));

            AssignHandle(owner); // route owner-drawn submenu messages to the shell extension
            Win32.SetForegroundWindow(owner);
            uint command = Win32.TrackPopupMenuEx(menu, Win32.TPM_RETURNCMD | Win32.TPM_RIGHTBUTTON, screen.X, screen.Y, owner, IntPtr.Zero);
            Win32.PostMessage(owner, 0, IntPtr.Zero, IntPtr.Zero);
            ReleaseHandle();

            if (command >= FirstOwnId && command < FirstOwnId + ownActions.Count)
            {
                ownActions[(int)(command - FirstOwnId)]?.Invoke();
            }
            else if (command >= FirstShellId && command <= LastShellId)
            {
                uint offset = command - FirstShellId;
                string verb = Verb(cm, offset);
                if (VerbHandler?.Invoke(verb) != true)
                    Invoke(cm, owner, offset, folder, screen);
            }
        }
        finally
        {
            if (Handle != IntPtr.Zero) ReleaseHandle();
            if (menu != IntPtr.Zero) Win32.DestroyMenu(menu);
            if (context != null) Marshal.ReleaseComObject(context);
            context = null;
            if (dir != null) Marshal.ReleaseComObject(dir);
            if (desktop != null) Marshal.ReleaseComObject(desktop);
            foreach (var p in pidls) Marshal.FreeCoTaskMem(p);
        }
    }

    private static void Invoke(IContextMenu cm, IntPtr owner, uint offset, string folder, Point screen)
    {
        const uint CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_PTINVOKE = 0x20000000;
        var info = new CMINVOKECOMMANDINFOEX
        {
            cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
            fMask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE,
            hwnd = owner,
            lpVerb = (IntPtr)offset,
            lpVerbW = (IntPtr)offset,
            lpDirectoryW = folder,
            nShow = 1,
            ptInvoke = screen,
        };
        int hr = cm.InvokeCommand(ref info);
        if (hr < 0 && hr != unchecked((int)0x800704C7) /* cancelled */)
            Core.Log.Info($"Shell command {offset} failed: 0x{hr:X8}");
    }

    /// <summary>A menu of Prostir+'s own entries only (zones, bars), in the same native style.</summary>
    public void ShowPlain(IntPtr owner, IReadOnlyList<MenuEntry> entries, Point screen)
    {
        var actions = new List<Action?>();
        IntPtr menu = Win32.CreatePopupMenu();
        try
        {
            Append(menu, entries, actions);
            Win32.SetForegroundWindow(owner);
            uint command = Win32.TrackPopupMenuEx(menu, Win32.TPM_RETURNCMD | Win32.TPM_RIGHTBUTTON, screen.X, screen.Y, owner, IntPtr.Zero);
            Win32.PostMessage(owner, 0, IntPtr.Zero, IntPtr.Zero);
            if (command >= FirstOwnId && command < FirstOwnId + actions.Count) actions[(int)(command - FirstOwnId)]?.Invoke();
        }
        finally { Win32.DestroyMenu(menu); }
    }

    private void Append(IntPtr menu, IReadOnlyList<MenuEntry> entries, List<Action?> actions)
    {
        foreach (var e in entries)
        {
            if (e.IsSeparator) { Win32.AppendMenu(menu, Win32.MF_SEPARATOR, UIntPtr.Zero, null); continue; }
            uint state = (e.Enabled ? 0 : Win32.MF_GRAYED) | (e.Checked ? Win32.MF_CHECKED : 0);
            if (e.Children != null)
            {
                IntPtr sub = Win32.CreatePopupMenu(); // owned by the parent menu once appended
                Append(sub, e.Children, actions);
                Win32.AppendMenu(menu, Win32.MF_POPUP | state, (UIntPtr)(ulong)sub.ToInt64(), e.Text);
            }
            else
            {
                Win32.AppendMenu(menu, Win32.MF_STRING | state, (UIntPtr)(FirstOwnId + (uint)actions.Count), e.Text);
                actions.Add(e.Action);
            }
        }
    }

    private static void RemoveHiddenVerbs(IContextMenu cm, IntPtr menu, int start)
    {
        for (int i = Win32.GetMenuItemCount(menu) - 1; i >= start; i--)
        {
            uint id = Win32.GetMenuItemID(menu, i);
            if (id == uint.MaxValue)
            {
                // A submenu: drop it when its commands are view/arrange verbs that DefView would handle.
                IntPtr sub = Win32.GetSubMenu(menu, i);
                if (sub != IntPtr.Zero && Win32.GetMenuItemCount(sub) > 0)
                {
                    uint first = Win32.GetMenuItemID(sub, 0);
                    if (first is >= FirstShellId and <= LastShellId && HiddenBackgroundVerbs.Contains(Verb(cm, first - FirstShellId)))
                        Win32.DeleteMenu(menu, (uint)i, Win32.MF_BYPOSITION);
                }
                continue;
            }
            if (id is >= FirstShellId and <= LastShellId && HiddenBackgroundVerbs.Contains(Verb(cm, id - FirstShellId)))
                Win32.DeleteMenu(menu, (uint)i, Win32.MF_BYPOSITION);
        }
    }

    private static string Plain(IntPtr menu, int position)
    {
        var text = new char[256];
        int n = Win32.GetMenuString(menu, (uint)position, text, text.Length, Win32.MF_BYPOSITION);
        return new string(text, 0, n).Replace("&", "").Trim();
    }

    /// <summary>
    /// Takes out the shell's "Delete" and any "Uninstall", then puts Prostir+'s "Delete" where the
    /// shell's was (or before "Rename"/"Properties"), so every file has exactly one, and it only
    /// ever moves the file itself to the Recycle Bin.
    /// </summary>
    private static void ReplaceDelete(IContextMenu cm, IntPtr menu, int start, string text, Action action, List<Action?> actions)
    {
        int at = -1;
        string plainText = text.Replace("&", "");
        for (int i = Win32.GetMenuItemCount(menu) - 1; i >= start; i--)
        {
            uint id = Win32.GetMenuItemID(menu, i);
            if (id == uint.MaxValue || IsSeparator(menu, i)) continue;
            string verb = id is >= FirstShellId and <= LastShellId ? Verb(cm, id - FirstShellId) : "";
            bool delete = verb.Equals("delete", StringComparison.OrdinalIgnoreCase);
            bool uninstall = verb.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
                || (!delete && Plain(menu, i).Equals(plainText, StringComparison.CurrentCultureIgnoreCase));
            if (!delete && !uninstall) continue;
            Win32.DeleteMenu(menu, (uint)i, Win32.MF_BYPOSITION);
            if (delete) at = i;
            else if (at > i) at--;
        }
        if (at < 0)
        {
            for (int i = start; i < Win32.GetMenuItemCount(menu) && at < 0; i++)
            {
                uint id = Win32.GetMenuItemID(menu, i);
                if (id is >= FirstShellId and <= LastShellId && Verb(cm, id - FirstShellId).ToLowerInvariant() is "rename" or "properties") at = i;
            }
            if (at < 0) at = Win32.GetMenuItemCount(menu);
        }
        Win32.InsertMenu(menu, (uint)at, Win32.MF_BYPOSITION | Win32.MF_STRING, (UIntPtr)(FirstOwnId + (uint)actions.Count), text);
        actions.Add(action);
    }

    /// <summary>Shell extensions add separators with their own IDs, so check the item type, not the ID.</summary>
    private static bool IsSeparator(IntPtr menu, int position)
        => Win32.GetSubMenu(menu, position) == IntPtr.Zero
           && (Win32.GetMenuState(menu, (uint)position, Win32.MF_BYPOSITION) & Win32.MF_SEPARATOR) != 0;

    private static void TidySeparators(IntPtr menu)
    {
        bool previousSeparator = true; // also removes a leading separator
        for (int i = 0; i < Win32.GetMenuItemCount(menu); i++)
        {
            bool separator = IsSeparator(menu, i);
            if (separator && previousSeparator) { Win32.DeleteMenu(menu, (uint)i, Win32.MF_BYPOSITION); i--; continue; }
            previousSeparator = separator;
        }
        int last = Win32.GetMenuItemCount(menu) - 1;
        if (last >= 0 && IsSeparator(menu, last))
            Win32.DeleteMenu(menu, (uint)last, Win32.MF_BYPOSITION);
    }

    private static string Verb(IContextMenu cm, uint offset)
    {
        IntPtr buffer = Marshal.AllocHGlobal(520);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            return cm.GetCommandString((UIntPtr)offset, GCS_VERBW, IntPtr.Zero, buffer, 260) >= 0
                ? Marshal.PtrToStringUni(buffer) ?? ""
                : "";
        }
        catch { return ""; } // some extensions throw for commands without verbs
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Records the menu structure for diagnostics (text and verb of each item).</summary>
    private static void Describe(IContextMenu cm, IntPtr menu)
    {
        LastDiagnostics.Clear();
        var text = new char[256];
        for (int i = 0; i < Win32.GetMenuItemCount(menu); i++)
        {
            int n = Win32.GetMenuString(menu, (uint)i, text, text.Length, Win32.MF_BYPOSITION);
            uint id = Win32.GetMenuItemID(menu, i);
            string verb = id is >= FirstShellId and <= LastShellId ? Verb(cm, id - FirstShellId) : "";
            string kind = IsSeparator(menu, i) ? "---" : id == uint.MaxValue ? "submenu" : id.ToString();
            LastDiagnostics.Add($"{new string(text, 0, n)} [{kind}] {verb}");
        }
    }

    protected override void WndProc(ref Message m)
    {
        // WM_INITMENUPOPUP, WM_DRAWITEM, WM_MEASUREITEM, WM_MENUCHAR: needed for "Send to", "Open with", 7-Zip icons.
        if (m.Msg is 0x117 or 0x2B or 0x2C or 0x120)
        {
            if (context is IContextMenu3 cm3 && cm3.HandleMenuMsg2((uint)m.Msg, m.WParam, m.LParam, out var result) == 0)
            {
                m.Result = result;
                return;
            }
            if (context is IContextMenu2 cm2 && cm2.HandleMenuMsg((uint)m.Msg, m.WParam, m.LParam) == 0)
            {
                m.Result = IntPtr.Zero;
                return;
            }
        }
        base.WndProc(ref m);
    }

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    private static T Take<T>(IntPtr unknown)
    {
        try { return (T)Marshal.GetObjectForIUnknown(unknown); }
        finally { Marshal.Release(unknown); }
    }
}
