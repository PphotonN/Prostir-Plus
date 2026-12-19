using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Prostir.Core;

/// <summary>
/// Prostir+ is the desktop: it must outlive whatever started it, and so must every program opened
/// from it. A process started from a terminal, an IDE, an AI agent, a packaged (MSIX) app, an
/// installer or a launcher often sits in that program's Windows job object, and its children land
/// in the same job. When that program quits or updates, Windows can end everything in the job at
/// once: Prostir+ and, say, the Blender window opened from a desktop icon, with no crash and no
/// trace. So a normal start inside a job starts itself again outside it and the first process exits:
/// first through Explorer (its own process is in no job, so neither is what it starts), else with
/// CREATE_BREAKAWAY_FROM_JOB, else it keeps running where it is.
/// </summary>
internal static class JobEscape
{
    /// <summary>Added to the relaunch's command line, so the new process never relaunches again.</summary>
    public const string RelaunchedFlag = "--relaunched";
    private const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;

    /// <summary>What happened at start, for the log once it is open.</summary>
    public static string Note { get; private set; } = "";

    /// <summary>True when a copy outside the job was started and this process should end now.</summary>
    public static bool RelaunchedOutsideJob(string[] args)
    {
        if (args.Contains(RelaunchedFlag, StringComparer.OrdinalIgnoreCase))
        {
            Note = IsInJob(out _) ? "Restarted outside the launcher's job (now in a job of its own starter)" : "Restarted outside the launcher's job";
            return false;
        }
        if (!IsInJob(out _)) return false;

        string exe = Environment.ProcessPath ?? "";
        string arguments = string.Join(" ", args.Append(RelaunchedFlag).Select(Quote));
        string? viaShell = TryThroughExplorer(exe, arguments);
        // Started by the sign-in task (see Autostart), so in Task Scheduler's job, possibly before
        // Explorer's desktop is up: wait for it (up to half a minute) rather than staying in the job.
        if (viaShell != null && args.Contains("--autostart", StringComparer.OrdinalIgnoreCase))
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (viaShell != null && waited.Elapsed < TimeSpan.FromSeconds(30))
            {
                Thread.Sleep(250);
                viaShell = TryThroughExplorer(exe, arguments);
            }
        }
        if (viaShell == null) return true;
        string? viaBreakaway = TryBreakaway(exe, arguments);
        if (viaBreakaway == null) return true;
        Note = $"Running inside the launcher's job (Explorer: {viaShell}; breakaway: {viaBreakaway})";
        return false;
    }

    private static string Quote(string a) => a.Length > 0 && !a.Any(c => c == ' ' || c == '\t' || c == '"') ? a : "\"" + a.Replace("\"", "\\\"") + "\"";

    private static bool IsInJob(out bool inJob) => IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out inJob) && inJob;

    /// <summary>Asks the desktop's own Explorer window to start us (null on success, else the reason).</summary>
    private static string? TryThroughExplorer(string exe, string arguments)
    {
        try
        {
            var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
            object location = 0;                      // CSIDL_DESKTOP
            object root = Type.Missing;
            object found = windows.FindWindowSW(ref location, ref root, 8 /* SWC_DESKTOP */, out _, 1 /* SWFO_NEEDDISPATCH */);
            var provider = (IServiceProvider)found;
            Guid topLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), shellBrowserIid = typeof(IShellBrowser).GUID;
            var browser = (IShellBrowser)provider.QueryService(ref topLevelBrowser, ref shellBrowserIid);
            var view = browser.QueryActiveShellView();
            Guid dispatchIid = new("00020400-0000-0000-C000-000000000046");
            dynamic folderView = view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref dispatchIid);
            dynamic shell = folderView.Application;
            shell.ShellExecute(exe, arguments, Environment.CurrentDirectory, "open", 1);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static string? TryBreakaway(string exe, string arguments)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        // CreateProcessW may write into the command line, so it gets its own buffer.
        bool ok = CreateProcessW(exe, new StringBuilder($"\"{exe}\" {arguments}"), IntPtr.Zero, IntPtr.Zero, false,
            CREATE_BREAKAWAY_FROM_JOB, IntPtr.Zero, Environment.CurrentDirectory, ref si, out var pi);
        if (!ok) return new Win32Exception(Marshal.GetLastWin32Error()).Message;
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return null;
    }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object window, int hwnd, int swClass, out int cookie);
        void RegisterPending(int threadId, ref object location, ref object root, int swClass, out int cookie);
        void Revoke(int cookie);
        void OnNavigate(int cookie, ref object location);
        void OnActivated(int cookie, bool active);
        [return: MarshalAs(UnmanagedType.IDispatch)] object FindWindowSW(ref object location, ref object root, int swClass, out int hwnd, int options);
        void OnCreated(int cookie, [MarshalAs(UnmanagedType.IUnknown)] object unknown);
        bool ProcessAttachDetach(bool attach);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object QueryService(ref Guid service, ref Guid riid);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void GetWindow(out IntPtr hwnd);
        void ContextSensitiveHelp(bool enter);
        void InsertMenusSB(IntPtr menu, IntPtr widths);
        void SetMenuSB(IntPtr menu, IntPtr olemenu, IntPtr activeObject);
        void RemoveMenusSB(IntPtr menu);
        void SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string text);
        void EnableModelessSB(bool enable);
        void TranslateAcceleratorSB(IntPtr msg, short id);
        void BrowseObject(IntPtr pidl, uint flags);
        void GetViewStateStream(uint mode, out IntPtr stream);
        void GetControlWindow(uint id, out IntPtr hwnd);
        void SendControlMsg(uint id, uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result);
        IShellView QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        void GetWindow(out IntPtr hwnd);
        void ContextSensitiveHelp(bool enter);
        void TranslateAccelerator(IntPtr msg);
        void EnableModeless(bool enable);
        void UIActivate(uint state);
        void Refresh();
        void CreateViewWindow(IntPtr previous, IntPtr settings, IntPtr browser, IntPtr rect, out IntPtr hwnd);
        void DestroyViewWindow();
        void GetCurrentInfo(IntPtr settings);
        void AddPropertySheetPages(uint reserved, IntPtr callback, IntPtr lParam);
        void SaveViewState();
        void SelectItem(IntPtr pidl, uint flags);
        [return: MarshalAs(UnmanagedType.IDispatch)] object GetItemObject(uint item, ref Guid riid);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? app, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref STARTUPINFO startup, out PROCESS_INFORMATION info);

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
