using System.Diagnostics;
using System.Drawing.Drawing2D;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Prostir.Core;
using Prostir.Desktop;
using Prostir.Interop;
using Prostir.Shell;

namespace Prostir.App;

/// <summary>
/// The running application: one desktop window per display, the tray icon, global hotkeys, and
/// recovery when displays change or Explorer restarts. Owns the services the windows share.
/// </summary>
internal sealed class ProstirApp : ApplicationContext
{
    private readonly Dictionary<string, DesktopWindow> windows = new();
    private readonly NotifyIcon tray;
    private readonly ToolStripMenuItem pauseItem;
    private readonly System.Windows.Forms.Timer watchdog = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer playback = new() { Interval = 1000 };
    private readonly HotkeyWindow hotkeys;
    private readonly RegisteredWaitHandle activation, exitSignal;
    private readonly SynchronizationContext ui;
    private Task<CoreWebView2Environment>? webEnvironment;
    private string displaySignature = "";
    // Connecting or removing a monitor is not one event: Windows reports several changes over a
    // second or two, first without the monitor's real id, and Explorer resizes the desktop last.
    // Prostir+ waits until the picture stops changing before it decides which space goes where,
    // then keeps checking for a few seconds that every desktop still sits on its own monitor.
    private readonly System.Windows.Forms.Timer settle = new() { Interval = 600 };
    private string settleSignature = "";
    private int settleWaits, placementPasses;
    private readonly Dictionary<string, int> webFailures = [];
    private bool paused, exiting, moving;
    private SettingsWindow? settings;
    private OverviewWindow? overview;
    private readonly WinTabHook winTab;

    public AppOptions Options { get; }
    public StateStore Store { get; }
    public SceneLibrary Scenes { get; }
    public WidgetFeeds Widgets { get; }
    /// <summary>The music's spectrum for scenes that move with the sound.</summary>
    public SpectrumFeed Spectrum { get; } = new();
    public Updater Updates { get; }
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 120_000 };
    private bool updateCheckManual;
    public IconProvider Icons { get; } = new();
    public LayoutService Layout { get; }
    public MenuBuilder Menus { get; }
    public string UiFolder { get; } = Path.Combine(AppContext.BaseDirectory, "ui");

    public ProstirApp(AppOptions options, string instanceKey)
    {
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        Options = options;
        Store = new StateStore(options.DataRoot);
        Scenes = new SceneLibrary(options.DataRoot, ui);
        Widgets = new WidgetFeeds(ui);
        Updates = new Updater(Store.Root);
        Updates.Changed += () => ui.Post(_ => OnUpdateChanged(), null);
        Scenes.Changed += () => { foreach (var w in windows.Values) w.SendState(); settings?.SendState(); };
        Layout = new LayoutService(this);
        Menus = new MenuBuilder(this);

        pauseItem = new ToolStripMenuItem(Text("pause"), null, (_, _) => { if (paused) Resume(); else Pause(); });
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem(Text("personalize"), null, (_, _) => OpenSettings()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(new ToolStripMenuItem(Text("overview"), null, (_, _) => ShowOverview()));
        menu.Items.Add(pauseItem);
        menu.Items.Add(new ToolStripMenuItem(Text("diagnostics"), null, (_, _) => OpenLog()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem(Text("exit"), null, (_, _) => Exit()));
        MenuRenderer.Apply(menu);
        Theme.ApplyToMenus();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
            Theme.ApplyToMenus(); // light/dark switched in Windows Settings
            MenuRenderer.Apply(menu);
        };
        tray = new NotifyIcon { Icon = AppIcon.Tray(paused: false), Text = "Prostir+", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenSettings(); };
        tray.BalloonTipClicked += (_, _) => { if (Updates.State is "available" or "ready") OpenSettings(null, "settings"); };
        // The first look for updates two minutes after start, then hourly whether a day has passed.
        updateTimer.Tick += (_, _) => { updateTimer.Interval = 3_600_000; CheckUpdatesIfDue(); };
        updateTimer.Start();

        hotkeys = new HotkeyWindow(this);
        winTab = new WinTabHook(delta => ui.Post(_ => OnWinTab(delta), null), () => ui.Post(_ => overview?.WinReleased(), null));
        ApplyWinTab();
        // Starting Prostir+ again (Start menu, shortcut) opens its settings instead of a second copy.
        activation = SingleInstance.Listen(instanceKey, "activate", () => ui.Post(_ => OpenSettings(), null));
        exitSignal = SingleInstance.Listen(instanceKey, "exit", () => ui.Post(_ => Exit(), null));

        SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged; // taskbar moved or resized → work area
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Application.ApplicationExit += (_, _) => Exit(); // Windows shutdown/logoff: flush state
        settle.Tick += (_, _) => Settle();
        watchdog.Tick += (_, _) => Watchdog();
        watchdog.Start();
        playback.Tick += (_, _) => UpdatePlayback();
        playback.Start();
        // React at once when another window takes the focus or windows are minimised/restored
        // (the timer above still catches windows moved to another display).
        foregroundProc = (_, _, _, _, _, _, _) => UpdatePlayback();
        foregroundHooks =
        [
            Win32.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, foregroundProc, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */),
            Win32.SetWinEventHook(0x0016, 0x0017, IntPtr.Zero, foregroundProc, 0, 0, 0),
        ];

        if (Options.Safe)
        {
            Log.Info("Safe mode");
            tray.Text = "Prostir+ — " + Text("safeMode");
            Notify(Text("safeModeTip"));
        }
        // Settings that say "start with Windows" but no entry for it: settings carried over from the
        // old name, or the entry was removed by a cleaner. Registers this copy.
        // (Off the UI thread: asking Task Scheduler takes a moment, and the desktop comes first.)
        if (Store.Data.Settings.StartWithWindows && !Options.Windowed)
            _ = Task.Run(() => { try { if (!Autostart.UsesTask(Options)) Autostart.Set(Options, true); } catch (Exception ex) { Log.Error("Autostart", ex); } });
        Reconcile();
        WatchHost();
        PrepareOverview(3000);
    }

    public string Text(string key) => Strings.Get(key, Store.Data.Settings.Language);

    public Task<CoreWebView2Environment> WebEnvironment() => webEnvironment ??= CreateWebEnvironment();

    /// <summary>The adapter the pages draw on, when chosen ("Вбудована графіка"); for the settings page.</summary>
    public string? GpuInUse { get; private set; }

    private Task<CoreWebView2Environment> CreateWebEnvironment()
    {
        // Backgrounds, scenes and widgets draw on the integrated graphics when the PC has two:
        // a desktop doesn't need the discrete card, and keeping it asleep saves a laptop's battery.
        // Applies to the browser processes Prostir+ starts; takes effect at the next start.
        if (Store.Data.Settings.Gpu == "integrated" && GpuAdapters.PowerSaving() is { } gpu)
        {
            string existing = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS") ?? "";
            Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", (existing + " --use-adapter-luid=" + gpu.Switch).Trim());
            GpuInUse = gpu.Name;
            Log.Info($"Drawing on {gpu.Name} ({gpu.Switch})");
        }
        return CoreWebView2Environment.CreateAsync(null, Path.Combine(Store.Root, "WebView"));
    }

    // ---- displays and spaces ---------------------------------------------------------------

    /// <summary>Brings windows in line with the connected displays and their assigned spaces.</summary>
    private void Reconcile()
    {
        if (paused || exiting || moving) return;
        var displays = DisplayInfo.Enumerate();
        displaySignature = DisplayInfo.Signature(displays);

        foreach (var id in windows.Keys.Where(id => displays.All(d => d.Id != id)).ToList())
        {
            windows[id].Dispose();
            windows.Remove(id);
        }

        // Saved choices win (two displays may show the same space); a display without one gets a
        // space no other display shows. The primary display chooses first.
        var data = Store.Data;
        bool resolved = displays.All(d => d.Resolved);
        if (resolved)
        {
            // Names like \\.\DISPLAY3 were saved by older builds while a monitor was still coming up.
            foreach (var key in data.Assignments.Keys.Where(k => k.StartsWith(@"\\.\", StringComparison.Ordinal)).ToList())
            {
                data.Assignments.Remove(key);
                Store.Touch();
            }
        }
        var used = new HashSet<string>();
        foreach (var display in displays.OrderByDescending(d => d.Primary))
        {
            Space? space = null;
            if (data.Assignments.TryGetValue(display.Id, out var saved))
                space = Store.Find(saved);
            space ??= data.Spaces.FirstOrDefault(s => !used.Contains(s.Id)) ?? Store.Create(NextSpaceName());
            used.Add(space.Id);
            if (display.Resolved && (!data.Assignments.TryGetValue(display.Id, out var current) || current != space.Id))
            {
                data.Assignments[display.Id] = space.Id;
                Store.Touch();
            }

            if (windows.TryGetValue(display.Id, out var window) && !Broken(window))
            {
                window.UpdateDisplay(display);
                if (window.Space.Id != space.Id) window.ShowSpace(space, "cut");
            }
            else
            {
                window?.Dispose();
                window = new DesktopWindow(this, display, space);
                windows[display.Id] = window;
                window.Show();
            }
            EnsureAttached(window);
        }
    }

    /// <summary>Displays changed: reconcile once they have stopped changing.</summary>
    private void ScheduleReconcile()
    {
        settleWaits = 0;
        settleSignature = "";
        settle.Stop();
        settle.Start();
    }

    private void Settle()
    {
        if (paused || exiting || moving) { settle.Stop(); return; }
        if (placementPasses > 0)
        {
            // After the windows are in place: Explorer may still resize the desktop under them.
            placementPasses--;
            FixPlacement();
            if (placementPasses == 0) settle.Stop();
            return;
        }
        var displays = DisplayInfo.Enumerate();
        string signature = DisplayInfo.Signature(displays);
        bool waiting = signature != settleSignature || displays.Any(d => !d.Resolved) || displays.Count == 0;
        settleSignature = signature;
        // Up to ~6 s; a PC whose monitors never report an interface path (some remote sessions,
        // virtual machines) still gets its desktops.
        if (waiting && ++settleWaits < 10) return;
        Reconcile();
        placementPasses = 8; // ~5 s
    }

    private Win32.WinEventProc? hostMovedProc; // kept alive: Windows calls it
    private IntPtr hostHook, watchedHost;
    private bool quickPlacing;

    /// <summary>
    /// Follows the Explorer desktop window itself. When a monitor is connected or removed, Explorer
    /// resizes it at once and every desktop inside slides with it (onto the wrong monitor, for the
    /// second or so before the displays settle); this puts them straight back the moment it happens.
    /// </summary>
    private void WatchHost()
    {
        if (Options.Windowed) return;
        IntPtr host = DesktopHost.FindShellHost();
        if (host == watchedHost) return;
        if (hostHook != IntPtr.Zero) { Win32.UnhookWinEvent(hostHook); hostHook = IntPtr.Zero; }
        watchedHost = host;
        if (host == IntPtr.Zero) return;
        Win32.GetWindowThreadProcessId(host, out uint pid);
        hostMovedProc ??= (_, _, hwnd, idObject, _, _, _) =>
        {
            if (hwnd == watchedHost && idObject == 0 /* OBJID_WINDOW */) QuickPlace();
        };
        hostHook = Win32.SetWinEventHook(0x800B, 0x800B /* EVENT_OBJECT_LOCATIONCHANGE */, IntPtr.Zero, hostMovedProc, pid, 0, 0);
    }

    /// <summary>
    /// Every desktop whose monitor is still there goes back over it; one whose monitor has gone is
    /// hidden until the full pass (after the displays settle) removes it or gives it a new place.
    /// </summary>
    private void QuickPlace()
    {
        if (Options.Windowed || paused || exiting || moving || quickPlacing) return;
        IntPtr host = watchedHost;
        if (host == IntPtr.Zero || !Win32.IsWindow(host)) return;
        quickPlacing = true;
        try
        {
            var monitors = Win32.LiveMonitors();
            foreach (var w in windows.Values)
            {
                if (Broken(w) || !DesktopHost.IsAttached(w, host)) continue;
                // Same place first; then the same adapter output (its resolution or position changed).
                var match = monitors.FirstOrDefault(m => m.Bounds == w.Display.Bounds);
                if (match.Bounds.IsEmpty) match = monitors.FirstOrDefault(m => m.Device == w.Display.Screen.DeviceName);
                if (match.Bounds.IsEmpty) DesktopHost.Hide(w);
                else if (!DesktopHost.IsPlaced(w, match.Work)) DesktopHost.Reposition(w, host, match.Work);
            }
        }
        finally { quickPlacing = false; }
        if (!settle.Enabled) ScheduleReconcile();
    }

    /// <summary>Puts back every desktop that no longer covers its own monitor.</summary>
    private void FixPlacement()
    {
        if (Options.Windowed) return;
        IntPtr host = DesktopHost.FindShellHost();
        if (host == IntPtr.Zero) return;
        foreach (var w in windows.Values)
        {
            if (Broken(w) || !DesktopHost.IsAttached(w, host) || DesktopHost.IsPlaced(w, w.Display.WorkArea)) continue;
            Log.Info($"Desktop on display {w.Display.Number} moved off its monitor — putting it back");
            DesktopHost.Reposition(w, host, w.Display.WorkArea);
        }
    }

    /// <summary>
    /// A desktop's browser could not start. While monitors come and go that is usually because the
    /// window was being replaced; try again a few times before telling the user.
    /// </summary>
    public void WebViewFailed(DesktopWindow window, Exception ex)
    {
        if (exiting || paused || window.IsDisposed) return;
        string id = window.Display.Id;
        int count = webFailures[id] = webFailures.GetValueOrDefault(id) + 1;
        if (count <= 3 && ex is not WebView2RuntimeNotFoundException)
        {
            Log.Info($"Desktop on display {window.Display.Number}: browser did not start, retry {count}");
            if (windows.TryGetValue(id, out var w) && w == window) windows.Remove(id);
            window.Dispose();
            var retry = new System.Windows.Forms.Timer { Interval = 800 * count };
            retry.Tick += (_, _) => { retry.Dispose(); Reconcile(); };
            retry.Start();
            return;
        }
        MessageBox.Show(Text("webViewFailed") + "\n\n" + ex.Message, "Prostir+", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Pause();
    }

    public void WebViewStarted(DesktopWindow window) => webFailures.Remove(window.Display.Id);

    private bool Broken(DesktopWindow w) => w.IsDisposed || w.Lost || !w.IsHandleCreated || !Win32.IsWindow(w.Handle);

    public bool Exiting => exiting;

    /// <summary>A desktop lost its window or browser view (see DesktopWindow.Lost): rebuild soon, once Explorer is back.</summary>
    public void DesktopLost(DesktopWindow window)
    {
        if (lostNoted) return;
        lostNoted = true;
        Log.Info($"Desktop on display {window.Display.Number} lost its window (Explorer ended?) — rebuilding");
        recover.Stop();
        recover.Start();
    }

    private bool lostNoted;
    private System.Windows.Forms.Timer? recoverTimer;
    private System.Windows.Forms.Timer recover => recoverTimer ??= MakeRecoverTimer();

    private System.Windows.Forms.Timer MakeRecoverTimer()
    {
        var t = new System.Windows.Forms.Timer { Interval = 500 };
        t.Tick += (_, _) =>
        {
            // Explorer needs a moment to come back; until its desktop window exists there is nothing to attach to.
            if (!Options.Windowed && DesktopHost.FindShellHost() == IntPtr.Zero) return;
            t.Stop();
            lostNoted = false;
            Reconcile();
            WatchHost();
        };
        return t;
    }

    private void EnsureAttached(DesktopWindow window)
    {
        if (Options.Windowed) return;
        IntPtr host = DesktopHost.FindShellHost();
        if (host == IntPtr.Zero) return; // Explorer is not running; the watchdog retries
        if (DesktopHost.IsAttached(window, host)) DesktopHost.Reposition(window, host, window.Display.WorkArea);
        else if (!DesktopHost.Attach(window, host, window.Display.WorkArea)) Log.Info($"Attach to desktop failed on display {window.Display.Number}");
    }

    /// <summary>Every 2 s: recovers from Explorer restarts and missed display notifications.</summary>
    private void Watchdog()
    {
        if (paused || exiting || moving) return;
        var displays = DisplayInfo.Enumerate();
        bool topologyChanged = DisplayInfo.Signature(displays) != displaySignature;
        IntPtr host = Options.Windowed ? IntPtr.Zero : DesktopHost.FindShellHost();
        // Broken first: IsAttached reads Handle, which would quietly rebuild a destroyed window.
        bool detached = windows.Values.Any(Broken)
            || (!Options.Windowed && host != IntPtr.Zero && windows.Values.Any(w => !DesktopHost.IsAttached(w, host)));
        if (detached)
        {
            Log.Info("Desktop host changed (Explorer restart?) — reattaching");
            Reconcile();
            WatchHost();
        }
        else if (topologyChanged || windows.Count != displays.Count)
        {
            if (!settle.Enabled) ScheduleReconcile();
        }
        else FixPlacement();
    }

    /// <summary>
    /// Every second: video and slideshow backgrounds pause while a maximized or full-screen window
    /// covers their display (nobody sees them, and games and video calls get the GPU), and on
    /// battery when the space asks for it.
    /// </summary>
    private Win32.WinEventProc? foregroundProc; // kept alive: Windows calls it
    private IntPtr[] foregroundHooks = [];

    public static bool HasBattery => !SystemInformation.PowerStatus.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery);

    /// <summary>
    /// Power saver on now: always, or while a laptop runs on battery. Everything stays the same to
    /// look at, but scenes draw at a lower resolution and at most 30 frames a second, the equalizer
    /// at 20, system readings come every 5 s at most, and decorative motion (the drifting glow) rests.
    /// </summary>
    public bool SaverActive { get; private set; }

    public void UpdateSaver()
    {
        string mode = Store.Data.Settings.Saver;
        bool onBattery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
        bool active = mode == "always" || (mode == "battery" && onBattery);
        if (active == SaverActive && windowsSaverKnown) return;
        windowsSaverKnown = true;
        SaverActive = active;
        Log.Info($"Power saver {(active ? "on" : "off")} ({mode}{(onBattery ? ", on battery" : "")})");
        foreach (var w in windows.Values) if (!w.IsDisposed) w.SetSaver(active);
        Widgets.SetSaver(active);
        Spectrum.SetSaver(active);
        if (settings is { IsDisposed: false }) settings.SendState();
    }
    private bool windowsSaverKnown;

    private void UpdatePlayback()
    {
        if (paused || exiting) return;
        UpdateSaver();
        bool onBattery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
        IntPtr front = Win32.GetForegroundWindow();
        foreach (var w in windows.Values)
        {
            if (w.IsDisposed) continue;
            bool hidden = Covers(front, w);
            w.SetWidgetsHidden(hidden); // nobody sees them: no clock ticks, no measuring
            bool covered = Store.Data.Settings.PauseOnCover && hidden;
            bool resting = Store.Data.Settings.PauseWhenUnfocused && AppFocusedOn(front, w);
            w.SetPlaybackPaused(covered || resting || (onBattery && w.Space.Background.PauseOnBattery));
        }
    }

    // Windows' own surfaces: Start, search, Alt+Tab, the taskbar, the desktop itself.
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow", "MultitaskingViewFrame",
        "ForegroundStaging", "Windows.UI.Core.CoreWindow",
    };

    /// <summary>
    /// An app (not Prostir+, not the shell) has the focus and sits on this display: the desktop
    /// there is not what the user is looking at, so its video can rest.
    /// </summary>
    private static bool AppFocusedOn(IntPtr front, DesktopWindow w)
    {
        if (front == IntPtr.Zero || !Win32.IsWindowVisible(front) || Win32.IsIconic(front)) return false;
        Win32.GetWindowThreadProcessId(front, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;
        if (ShellClasses.Contains(Win32.ClassName(front))) return false;
        return Screen.FromHandle(front).DeviceName == w.Display.Screen.DeviceName;
    }

    private static bool Covers(IntPtr front, DesktopWindow w)
    {
        if (w.Lost || !w.IsHandleCreated || front == IntPtr.Zero || front == w.Handle || !Win32.IsWindowVisible(front)) return false;
        var cls = Win32.ClassName(front);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (!Win32.GetWindowRect(front, out var r)) return false;
        var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        var screen = w.Display.Bounds;
        if (!screen.IntersectsWith(rect)) return false;
        var overlap = Rectangle.Intersect(screen, rect);
        return Win32.IsZoomed(front) && Screen.FromHandle(front).Bounds == screen
            || (long)overlap.Width * overlap.Height >= (long)screen.Width * screen.Height * 95 / 100;
    }

    private void OnDisplaysChanged(object? sender, EventArgs e) => ui.Post(_ => ScheduleReconcile(), null);

    private void OnPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.General) ui.Post(_ => ScheduleReconcile(), null);
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) ui.Post(_ => ScheduleReconcile(), null);
    }

    public string NextSpaceName()
    {
        for (int i = Store.Data.Spaces.Count + 1; ; i++)
        {
            string name = string.Format(Text("spaceName"), i);
            if (Store.Data.Spaces.All(s => s.Name != name)) return name;
        }
    }

    /// <summary>Overview pictures: &lt;data&gt;\Previews\&lt;space id&gt;.jpg (ids are checked, nothing else is served).</summary>
    public string PreviewFile(string spaceId) =>
        Guid.TryParseExact(spaceId, "N", out _) ? Path.Combine(Store.Root, "Previews", spaceId + ".jpg") : Path.Combine(Store.Root, "Previews", "none");

    /// <summary>The overview of all spaces on the display under the cursor.</summary>
    /// <summary>Win+Tab opens the overview; further Tabs with Win held move the choice.</summary>
    private void OnWinTab(int delta)
    {
        if (overview is { IsDisposed: false } open) open.Cycle(delta);
        else ShowOverview();
    }

    /// <summary>Tests: delta ±1 as Win+Tab / Win+Shift+Tab, 0 as releasing Win.</summary>
    public void SimulateWinTab(int delta)
    {
        if (delta == 0) overview?.WinReleased();
        else OnWinTab(delta);
    }

    private OverviewWindow? spareOverview;

    /// <summary>Loads the next overview in the background, so Win+Tab only has to show it.</summary>
    private async void PrepareOverview(int delayMs)
    {
        if (spareOverview is { IsDisposed: false } || exiting) return;
        var spare = spareOverview = new OverviewWindow(this);
        await Task.Delay(delayMs); // not while something else is starting or animating
        if (!spare.IsDisposed && !exiting) await spare.Warm();
    }

    public async void ShowOverview()
    {
        if (paused || exiting) return;
        if (overview is { IsDisposed: false }) { overview.Close(); return; }
        var screen = Screen.FromPoint(Cursor.Position);
        var window = windows.Values.FirstOrDefault(w => w.Display.Screen.DeviceName == screen.DeviceName) ?? windows.Values.FirstOrDefault();
        if (window == null) return;
        // Opens at once with the saved pictures; fresh ones of the visible desktops follow after
        // the entrance animation (taking them at the same moment would make it stutter).
        var open = spareOverview is { IsDisposed: false } spare ? spare : new OverviewWindow(this);
        spareOverview = null;
        overview = open;
        open.FormClosed += (_, _) =>
        {
            if (overview == open) overview = null;
            open.Dispose();
            PrepareOverview(800);
        };
        open.Open(window);
        await Task.Delay(450);
        if (overview != open) return;
        await Task.WhenAll(windows.Values.Select(w => w.CapturePreview()));
        overview?.SendState();
    }

    /// <summary>Win+Tab: Prostir+ overview (setting on, not paused) or Windows Task View.</summary>
    public void ApplyWinTab()
    {
        if (Store.Data.Settings.WinTabOverview && !paused && !exiting) winTab.Enable();
        else winTab.Disable();
    }

    public bool WinTabActive => winTab.Enabled;

    /// <summary>Moves a space to a position in the list (overview drag and drop).</summary>
    public void MoveSpaceTo(Space space, int index)
    {
        var list = Store.Data.Spaces;
        if (!list.Remove(space)) return;
        list.Insert(Math.Clamp(index, 0, list.Count), space);
        Store.Touch();
        RefreshAll();
    }

    /// <summary>
    /// Shows a space on the window's display. Other displays keep what they show, even the same
    /// space (then both show it); nothing swaps. <paramref name="capture"/>: take a picture of the
    /// leaving space for the overview (the overview has just taken fresh ones itself). It is not
    /// waited for: the page covers the switch with a still copy of the old space, so the picture
    /// shows the old space either way.
    /// </summary>
    public void Switch(DesktopWindow window, Space space, bool capture = true, string transition = "slide", string? handoff = null)
    {
        if (window.Space.Id == space.Id || window.IsDisposed) return;
        if (capture) _ = window.CapturePreview();
        Store.Data.Assignments[window.Display.Id] = space.Id;
        Store.Touch();
        window.ShowSpace(space, transition, handoff);
        foreach (var w in windows.Values) w.SendState(); // space lists in menus changed
    }

    public void Cycle(DesktopWindow window, int delta)
    {
        var all = Store.Data.Spaces;
        if (all.Count < 2) return;
        int i = all.FindIndex(s => s.Id == window.Space.Id);
        Switch(window, all[((i + delta) % all.Count + all.Count) % all.Count]);
    }

    public void CycleUnderCursor(int delta)
    {
        var screen = Screen.FromPoint(Cursor.Position);
        var window = windows.Values.FirstOrDefault(w => w.Display.Screen.DeviceName == screen.DeviceName);
        if (window != null) Cycle(window, delta);
    }

    /// <summary>Re-sends a space's state to the display showing it, and to the settings window.</summary>
    public void Refresh(Space space, DesktopWindow? except = null)
    {
        foreach (var w in windows.Values.Where(w => w.Space.Id == space.Id && w != except)) w.SendState();
        settings?.SendState();
    }

    /// <summary>Space list, names or display assignments changed: every window updates.</summary>
    public void RefreshAll()
    {
        foreach (var w in windows.Values) w.SendState();
        settings?.SendState();
        overview?.SendState();
    }

    public IReadOnlyCollection<DesktopWindow> Windows => windows.Values;


    // ---- settings window ---------------------------------------------------------------------

    public void OpenSettings(string? spaceId = null, string? page = null)
    {
        if (settings == null || settings.IsDisposed)
        {
            settings = new SettingsWindow(this);
            settings.FormClosed += (_, _) => settings = null;
        }
        settings.Open(spaceId, page);
    }

    // ---- spaces ----------------------------------------------------------------------------

    public Space CreateSpace(string? name = null)
    {
        var space = Store.Create(string.IsNullOrWhiteSpace(name) ? NextSpaceName() : name);
        RefreshAll();
        return space;
    }

    public void RenameSpace(Space space, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == space.Name) return;
        space.Name = name.Length > 60 ? name[..60] : name;
        Store.Touch();
        RefreshAll();
    }

    public void MoveSpace(Space space, int delta)
    {
        var list = Store.Data.Spaces;
        int i = list.IndexOf(space), j = Math.Clamp(i + delta, 0, list.Count - 1);
        if (i < 0 || i == j) return;
        list.RemoveAt(i);
        list.Insert(j, space);
        Store.Touch();
        RefreshAll();
    }

    /// <summary>
    /// Removes a space from the list. Its desktop folder and files stay on disk (archived spaces can
    /// be restored); a display that showed it switches to another space.
    /// </summary>
    public void ArchiveSpace(Space space)
    {
        if (Store.Data.Spaces.Count < 2 || !Store.Data.Spaces.Remove(space)) return;
        Store.Data.ArchivedSpaces.Add(space);
        foreach (var key in Store.Data.Assignments.Where(a => a.Value == space.Id).Select(a => a.Key).ToList())
            Store.Data.Assignments.Remove(key);
        Store.Touch();
        Log.Info($"Space archived: {space.Name}");
        foreach (var w in windows.Values.Where(w => w.Space.Id == space.Id).ToList())
        {
            var free = Store.Data.Spaces.FirstOrDefault(s => windows.Values.All(o => o.Space.Id != s.Id)) ?? CreateSpace();
            Store.Data.Assignments[w.Display.Id] = free.Id;
            w.ShowSpace(free);
        }
        RefreshAll();
    }

    public void RestoreSpace(string id)
    {
        var space = Store.Data.ArchivedSpaces.FirstOrDefault(s => s.Id == id);
        if (space == null) return;
        Store.Data.ArchivedSpaces.Remove(space);
        Store.Data.Spaces.Add(space);
        Store.Touch();
        RefreshAll();
    }

    /// <summary>Shows a space on a display (by display id).</summary>
    public void Assign(string displayId, Space space)
    {
        if (windows.TryGetValue(displayId, out var window)) Switch(window, space);
        settings?.SendState();
    }

    public void SetStartWithWindows(bool enabled)
    {
        Autostart.Set(Options, enabled);
        Store.Data.Settings.StartWithWindows = enabled;
        Store.Touch();
    }

    /// <summary>
    /// Moves every space's folder (with its files) into another folder, e.g. on a drive other than
    /// C:, with the Windows copy progress. All or nothing: if the move is cancelled or fails, what
    /// was moved goes back and the setting is unchanged. Returns an error text, or null.
    /// </summary>
    public string? MoveDesktops(string target, IntPtr owner)
    {
        string current = Path.GetFullPath(Store.DesktopsBase).TrimEnd('\\');
        target = Path.GetFullPath(target).TrimEnd('\\');
        if (string.Equals(target, current, StringComparison.OrdinalIgnoreCase)) return null;
        if (target.StartsWith(current + "\\", StringComparison.OrdinalIgnoreCase)) return Text("folderInsideCurrent");
        if (Path.GetPathRoot(target) is not { } root || !Directory.Exists(root)) return Text("folderUnavailable");

        var ids = Store.Data.Spaces.Concat(Store.Data.ArchivedSpaces).Select(s => s.Id)
            .Where(id => Directory.Exists(Path.Combine(current, id))).ToList();
        if (ids.FirstOrDefault(id => Directory.Exists(Path.Combine(target, id))) is { } clash)
            return string.Format(Text("folderTaken"), Path.Combine(target, clash));

        bool sameVolume = string.Equals(Path.GetPathRoot(current), root, StringComparison.OrdinalIgnoreCase);
        if (!sameVolume)
        {
            long need = ids.Sum(id => FolderSize(Path.Combine(current, id)));
            long free = new DriveInfo(root).AvailableFreeSpace;
            if (free < need + (64L << 20)) return string.Format(Text("folderNoSpace"), Bytes(need), Bytes(free));
        }

        try { Directory.CreateDirectory(target); }
        catch (Exception ex) { return ex.Message; }

        // Desktop windows watch their folders: close them while the folders move.
        moving = true;
        foreach (var w in windows.Values) w.Dispose();
        windows.Clear();
        try
        {
            Log.Info($"Moving desktops {current} → {target}");
            bool ok = ids.Count == 0 || ShellOps.Transfer(ids.Select(id => Path.Combine(current, id)), target, move: true, owner);
            var moved = ids.Where(id => Directory.Exists(Path.Combine(target, id)) && !Directory.Exists(Path.Combine(current, id))).ToList();
            if (!ok || moved.Count != ids.Count)
            {
                Log.Info($"Move incomplete ({moved.Count}/{ids.Count}); moving back");
                if (moved.Count > 0) ShellOps.Transfer(moved.Select(id => Path.Combine(target, id)), current, move: true, owner);
                return Text("folderMoveCancelled");
            }
            Store.Data.Settings.DesktopsFolder = string.Equals(target, Store.DefaultDesktopsBase.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? null : target;
            Store.SaveNow();
            try { if (!string.Equals(current, Store.DefaultDesktopsBase.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && !Directory.EnumerateFileSystemEntries(current).Any()) Directory.Delete(current); }
            catch { }
            Log.Info("Desktops moved");
            return null;
        }
        finally
        {
            moving = false;
            Reconcile();
            settings?.SendState();
        }
    }

    /// <summary>The Windows desktop folder of this user (follows OneDrive or another redirection).</summary>
    public static string WindowsDesktop =>
        DevTools && Environment.GetEnvironmentVariable("PROSTIR_TEST_WINDOWS_DESKTOP") is { Length: > 0 } test
            ? test // tests use a scratch folder in place of the real Windows desktop
            : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>
    /// The desktop shared by all users (C:\Users\Public\Desktop), where installers put shortcuts;
    /// Windows shows it together with the user's own. Changing it needs administrator rights, which
    /// Windows asks for during the move. Tests use a scratch folder, or none at all.
    /// </summary>
    public static string? CommonDesktop =>
        DevTools
            ? Environment.GetEnvironmentVariable("PROSTIR_TEST_COMMON_DESKTOP") is { Length: > 0 } test ? test : null
            : Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    /// <summary>Everything Windows shows on its desktop: the user's own files and the shared ones.</summary>
    public List<string> WindowsDesktopItems()
    {
        var items = MovableItems(WindowsDesktop);
        if (CommonDesktop is { Length: > 0 } common && !string.Equals(common, WindowsDesktop, StringComparison.OrdinalIgnoreCase))
            items.AddRange(MovableItems(common));
        return items;
    }

    private static bool DevTools => Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1";

    /// <summary>What a whole-desktop move takes: everything but desktop.ini and other hidden system files,
    /// and never a folder that holds Prostir+'s own data or desktops.</summary>
    public List<string> MovableItems(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        string[] keep = [Path.GetFullPath(Store.Root).TrimEnd('\\'), Path.GetFullPath(Store.DesktopsBase).TrimEnd('\\')];
        try
        {
            return Directory.EnumerateFileSystemEntries(folder)
                .Where(path =>
                {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.Hidden) != 0 && (attributes & FileAttributes.System) != 0) return false;
                    if (string.Equals(Path.GetFileName(path), "desktop.ini", StringComparison.OrdinalIgnoreCase)) return false;
                    string full = Path.GetFullPath(path).TrimEnd('\\');
                    return !keep.Any(k => string.Equals(k, full, StringComparison.OrdinalIgnoreCase) || k.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase));
                })
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Error("List " + folder, ex);
            return [];
        }
    }

    /// <summary>
    /// Moves (not copies) every file and folder from the Windows desktop into a space, or from the space
    /// back to the Windows desktop, with the system progress, conflict and undo handling.
    /// Asks first; returns what to tell the user, or null when nothing was done.
    /// </summary>
    public string? MoveWindowsDesktop(Space space, bool toSpace, IWin32Window? owner, bool ask = true)
    {
        string windowsDesktop = WindowsDesktop, spaceFolder = Store.Folder(space);
        string from = toSpace ? windowsDesktop : spaceFolder, to = toSpace ? spaceFolder : windowsDesktop;
        var options = owner == null ? MessageBoxOptions.DefaultDesktopOnly : 0;
        if (string.IsNullOrEmpty(windowsDesktop) || !Directory.Exists(windowsDesktop))
            return Text("winDesktopMissing");

        var items = toSpace ? WindowsDesktopItems() : MovableItems(from);
        int shared = toSpace && CommonDesktop is { Length: > 0 } common
            ? items.Count(p => string.Equals(Path.GetDirectoryName(p), common.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            : 0;
        if (items.Count == 0)
            return string.Format(Text(toSpace ? "winDesktopEmpty" : "spaceEmpty"), space.Name);

        long size = items.Sum(p => Directory.Exists(p) ? FolderSize(p) : SafeLength(p));
        bool sameVolume = string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase);
        if (!sameVolume && Path.GetPathRoot(to) is { } root && Directory.Exists(root))
        {
            long free = new DriveInfo(root).AvailableFreeSpace;
            if (free < size + (64L << 20)) return string.Format(Text("folderNoSpace"), Bytes(size), Bytes(free));
        }

        string question = string.Format(Text(toSpace ? "winDesktopInConfirm" : "winDesktopOutConfirm"), items.Count, Bytes(size), space.Name);
        if (shared > 0) question += "\n\n" + string.Format(Text("winDesktopShared"), shared);
        if ((ask || !DevTools) && MessageBox.Show(owner, question, "Prostir+", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, options) != DialogResult.Yes)
            return null;

        Directory.CreateDirectory(to);
        Log.Info($"Moving {items.Count} items {from}{(shared > 0 ? $" (+{shared} from the shared desktop)" : "")} → {to}");
        ShellOps.Transfer(items, to, move: true, owner?.Handle ?? IntPtr.Zero);
        int left = items.Count(p => File.Exists(p) || Directory.Exists(p));
        Log.Info($"Moved {items.Count - left} of {items.Count}");
        RefreshAll();
        settings?.SendState();
        return left == 0
            ? string.Format(Text(toSpace ? "winDesktopInDone" : "winDesktopOutDone"), items.Count, space.Name)
            : string.Format(Text("winDesktopPartial"), items.Count - left, items.Count);
    }

    /// <summary>From the desktop menu: the questions and the result in message boxes on top of the desktop.</summary>
    public void MoveWindowsDesktopFromMenu(Space space, bool toSpace)
    {
        string? result = MoveWindowsDesktop(space, toSpace, owner: null);
        if (result != null) MessageBox.Show(result, "Prostir+", MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
    }

    private static long SafeLength(string file)
    {
        try { return new FileInfo(file).Length; }
        catch { return 0; }
    }

    private static long FolderSize(string folder)
    {
        try { return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }).Sum(f => f.Length); }
        catch { return 0; }
    }

    public static string Bytes(long bytes) => bytes switch
    {
        < 1L << 20 => $"{bytes / 1024.0:0} KB",
        < 1L << 30 => $"{bytes / 1048576.0:0.#} MB",
        _ => $"{bytes / 1073741824.0:0.##} GB",
    };

    // ---- lifecycle -------------------------------------------------------------------------

    /// <summary>Removes Prostir+ from the desktop; the original Windows desktop is visible again.</summary>
    public void Pause()
    {
        paused = true;
        ApplyWinTab();
        SetTrayIcon();
        foreach (var w in windows.Values) w.Dispose();
        windows.Clear();
        pauseItem.Text = Text("resume");
        tray.Text = "Prostir+ — " + Text("resume").ToLowerInvariant();
        Notify(Text("pausedTip"));
    }

    public void Resume()
    {
        paused = false;
        ApplyWinTab();
        SetTrayIcon();
        pauseItem.Text = Text("pause");
        tray.Text = "Prostir+";
        Reconcile();
    }

    public void Exit()
    {
        if (exiting) return;
        exiting = true;
        watchdog.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        activation.Unregister(null);
        exitSignal.Unregister(null);
        hotkeys.Dispose();
        winTab.Dispose();
        foreach (var h in foregroundHooks) if (h != IntPtr.Zero) Win32.UnhookWinEvent(h);
        if (hostHook != IntPtr.Zero) Win32.UnhookWinEvent(hostHook);
        spareOverview?.Dispose();
        overview?.Dispose();
        Scenes.Dispose();
        Widgets.Dispose();
        Spectrum.Dispose();
        updateTimer.Dispose();
        Updates.Dispose();
        foreach (var w in windows.Values) w.Dispose();
        windows.Clear();
        settings?.Close();
        Store.Dispose();
        Icons.Dispose();
        tray.Visible = false;
        tray.Dispose();
        // A clean exit: the next start must not think Prostir+ crashed (Program.cs writes this marker).
        try { File.Delete(Path.Combine(Options.DataRoot, "running.marker")); } catch { }
        Log.Info("Exit");
        ExitThread();
    }

    public void BeginExit() => ui.Post(_ => Exit(), null);

    /// <summary>
    /// Windows is signing out or shutting down and may end the process within seconds. What matters
    /// is done first: the state is saved and the crash marker removed, so the next start is a normal
    /// one even if Windows cuts the rest of the clean-up short.
    /// </summary>
    public void EndSession()
    {
        Log.Info("Windows is ending the session");
        try { Store.SaveNow(); } catch (Exception ex) { Log.Error("Save at session end", ex); }
        try { File.Delete(Path.Combine(Options.DataRoot, "running.marker")); } catch { }
        Exit();
    }

    private void SetTrayIcon()
    {
        var old = tray.Icon;
        tray.Icon = AppIcon.Tray(paused);
        old?.Dispose();
    }

    private void CheckUpdatesIfDue()
    {
        var s = Store.Data.Settings;
        if (!s.CheckUpdates || Options.Windowed) return;
        if (s.LastUpdateCheck is { } last && DateTime.Now - last < TimeSpan.FromHours(23)) return;
        updateCheckManual = false;
        _ = Updates.CheckAsync(manual: false);
    }

    public void CheckUpdatesNow()
    {
        updateCheckManual = true;
        _ = Updates.CheckAsync(manual: true);
    }

    private void OnUpdateChanged()
    {
        if (Updates.LastCheck is { } at && Store.Data.Settings.LastUpdateCheck != at && Updates.State != "checking")
        {
            Store.Data.Settings.LastUpdateCheck = at;
            Store.Touch();
        }
        // Found on its own: say so once per version, in the tray; the settings page has the button.
        if (Updates.State == "available" && !updateCheckManual && Updates.Latest is { } release && Store.Data.Settings.NotifiedVersion != release.Tag)
        {
            Store.Data.Settings.NotifiedVersion = release.Tag;
            Store.Touch();
            Notify(string.Format(Text("updateAvailable"), release.Version));
        }
        if (settings is { IsDisposed: false }) settings.SendState();
    }

    private void Notify(string text)
    {
        tray.BalloonTipTitle = "Prostir+";
        tray.BalloonTipText = text;
        tray.ShowBalloonTip(4000);
    }

    private void OpenLog()
    {
        string file = Path.Combine(Store.Root, "prostir.log");
        if (File.Exists(file)) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }

    /// <summary>
    /// A hidden window for Windows' session messages. Prostir+ registers no global hotkeys: key
    /// combinations like Ctrl+Alt+arrows belong to work software. Only Win+Tab is taken (WinTabHook).
    /// </summary>
    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private readonly ProstirApp app;

        public HotkeyWindow(ProstirApp app)
        {
            this.app = app;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            // Windows asks the app to close: sign-out, shutdown, restart, or "taskkill" without /F.
            // Close cleanly, so the state is saved and the next start does not offer safe mode.
            if (m.Msg == 0x0011 /* WM_QUERYENDSESSION */) { m.Result = 1; return; }
            if (m.Msg == 0x0016 /* WM_ENDSESSION */ && m.WParam != IntPtr.Zero) { app.EndSession(); return; }
            if (m.Msg == 0x0010 /* WM_CLOSE */) { app.BeginExit(); return; }
            base.WndProc(ref m);
        }

        public void Dispose() => DestroyHandle();
    }
}
