using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Prostir.App;
using Prostir.Core;
using Prostir.Interop;
using Prostir.Shell;

namespace Prostir.Desktop;

/// <summary>
/// The surface of one display: a borderless window inside the Explorer desktop, hosting the
/// desktop UI in WebView2. It shows one space at a time and does all file work for it.
/// </summary>
internal sealed class DesktopWindow : Form
{
    public const string AppHost = "app.prostir.local";
    public const string IconHost = "icons.prostir.local";

    private readonly ProstirApp app;
    private readonly WebView2 web = new() { Dock = DockStyle.Fill };
    private readonly ShellContextMenu shellMenu = new();
    private readonly DesktopDropTarget dropTarget;
    private readonly System.Windows.Forms.Timer dragOutTimer = new() { Interval = 30 };
    private readonly DropCatcher dropCatcher;
    private readonly System.Windows.Forms.Timer catcherTimer = new() { Interval = 200 };
    private List<string> draggingNames = new();
    private DropRegions regions = DropRegions.Empty;
    private FolderWatcher? watcher;
    private List<DesktopItem> items = new();
    private bool ready;
    private int listVersion;

    public DisplayInfo Display { get; private set; }
    public Space Space { get; private set; }
    public string Folder => app.Store.Folder(Space);
    public bool Ready => ready;

    public DesktopWindow(ProstirApp app, DisplayInfo display, Space space)
    {
        this.app = app;
        Display = display;
        Space = space;

        Text = $"Prostir+ — дисплей {display.Number}";
        Icon = AppIcon.Window();
        BackColor = Color.FromArgb(11, 20, 48);
        StartPosition = FormStartPosition.Manual;
        if (app.Options.Windowed)
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            ClientSize = new Size(1280, 760);
            Location = new Point(display.WorkArea.X + 40 + display.Number * 30, display.WorkArea.Y + 40 + display.Number * 30);
        }
        else
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            Bounds = display.WorkArea;
        }
        Controls.Add(web);
        shellMenu.VerbHandler = HandleShellVerb;
        dropTarget = new DesktopDropTarget(this);
        dropCatcher = new DropCatcher(this);
        catcherTimer.Tick += (_, _) => CheckDropCatcher();
        dragOutTimer.Tick += (_, _) => CheckDragOut();
    }

    /// <summary>On the desktop these windows are part of the desktop, not app windows: never in the taskbar or Alt+Tab.</summary>
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (app is null || !app.Options.Windowed) cp.ExStyle |= 0x80 /* WS_EX_TOOLWINDOW */;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (app.Options.Windowed) Theme.ApplyToTitleBar(Handle);
    }

    /// <summary>
    /// The window was destroyed from outside: Explorer, which holds it, ended (crashed, killed, or
    /// restarted by an installer) and took the window and its browser view with it. WinForms would
    /// quietly make a new, empty window the next time anything touches Handle, so the app must not
    /// reuse this one: it builds a new desktop instead.
    /// </summary>
    public bool Lost
    {
        get => lost || web.IsDisposed; // the browser view disposes itself when its window is destroyed
        private set => lost = value;
    }
    private bool lost;

    protected override void OnHandleDestroyed(EventArgs e)
    {
        dropTarget.Revoke(Handle);
        if (!RecreatingHandle && !Disposing && !IsDisposed && !app.Exiting)
        {
            Lost = true;
            ready = false;
            app.DesktopLost(this);
        }
        base.OnHandleDestroyed(e);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            await InitializeWebView();
            Application.OleRequired();
            // The page's windows belong to the WebView2 browser process and have no drop target of
            // their own, so OLE walks up to this window: one registration covers the whole surface.
            dropTarget.Register(Handle);
            app.WebViewStarted(this);
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 start", ex);
            app.WebViewFailed(this, ex);
        }
    }

    private async Task InitializeWebView()
    {
        web.DefaultBackgroundColor = BackColor;
        await web.EnsureCoreWebView2Async(await app.WebEnvironment());
        var core = web.CoreWebView2;
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1";
        // The page has to see drags coming in (it then asks for the DropCatcher); the drop itself
        // is taken by DesktopDropTarget. Navigating to a dropped file is blocked below.
        web.AllowExternalDrop = true;

        core.SetVirtualHostNameToFolderMapping(AppHost, app.UiFolder, CoreWebView2HostResourceAccessKind.Deny);
        core.AddWebResourceRequestedFilter($"https://{IconHost}/*", CoreWebView2WebResourceContext.Image);
        core.AddWebResourceRequestedFilter($"https://{MediaLibrary.Host}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResourceRequested;
        core.NavigationStarting += (_, a) => { if (!a.Uri.StartsWith($"https://{AppHost}/", StringComparison.OrdinalIgnoreCase)) a.Cancel = true; };
        core.NewWindowRequested += (_, a) => a.Handled = true;
        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += (_, a) =>
        {
            Log.Info($"WebView2 process failed: {a.ProcessFailedKind}");
            if (a.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                core.Reload();
            else if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                // Nothing left to reload in: a new desktop with a new browser view.
                Lost = true;
                ready = false;
                app.DesktopLost(this);
            }
        };
        core.Navigate($"https://{AppHost}/desktop.html");
    }

    // ---- showing a space -------------------------------------------------------------------

    private string? pendingTransition;

    /// <summary>The page has the new space's files and background on screen (after a switch).</summary>
    public event EventHandler? SpaceShown;

    /// <summary>The page shows the overview's zoomed picture full screen: the overview may leave.</summary>
    public event EventHandler? HandoffReady;

    private string? pendingHandoff;

    /// <param name="transition">"slide": the page animates from the old space to the new one;
    /// "cut": at once (the overview has already zoomed into the new space).</param>
    /// <param name="handoff">With "handoff": the preview picture the overview zoomed in to.</param>
    public void ShowSpace(Space space, string transition = "slide", string? handoff = null)
    {
        bool changed = space.Id != Space.Id;
        if (changed) { pendingTransition = transition; pendingHandoff = handoff; }
        Space = space;
        if (changed) { items = itemCache.GetValueOrDefault(space.Id) ?? new(); StartWatching(); }
        SendState();
        if (changed && items.Count > 0) Send(new { type = "items", spaceId = Space.Id, items });
        _ = RefreshItems();
    }

    public void UpdateDisplay(DisplayInfo display)
    {
        Display = display;
        if (!app.Options.Windowed && !IsDisposed) Bounds = display.WorkArea;
        SendState();
    }

    private void StartWatching()
    {
        watcher?.Dispose();
        Directory.CreateDirectory(Folder);
        watcher = new FolderWatcher(Folder);
        watcher.Changed += () => _ = RefreshItems();
        watcher.Renamed += (oldName, newName) => app.Layout.ItemRenamed(Space, oldName, newName);
    }

    // The last listing of each space shown here: a switch back shows its files at once, then refreshes.
    private readonly Dictionary<string, List<DesktopItem>> itemCache = new();

    /// <summary>
    /// Lists the other spaces' files in the background (the overview is open: a switch is likely),
    /// so the space chosen there shows its files in the very first frame.
    /// </summary>
    public void Prefetch(IEnumerable<Space> spaces)
    {
        foreach (var space in spaces.Where(s => s.Id != Space.Id).ToList())
        {
            string folder = app.Store.Folder(space), id = space.Id;
            _ = Task.Run(() => Directory.Exists(folder) ? ShellItems.List(folder) : null).ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion && t.Result != null && !IsDisposed && id != Space.Id) itemCache[id] = t.Result;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private async Task RefreshItems()
    {
        int version = ++listVersion;
        string folder = Folder, spaceId = Space.Id;
        var list = await Task.Run(() => ShellItems.List(folder));
        if (version != listVersion || IsDisposed) return; // a newer listing is on its way
        items = list;
        itemCache[spaceId] = list;
        Send(new { type = "items", spaceId = Space.Id, items });
    }

    public void SendState()
    {
        if (!ready) return;
        Send(new
        {
            type = "state",
            space = Space,
            display = new { id = Display.Id, number = Display.Number, name = Display.Name, primary = Display.Primary },
            spaces = app.Store.Data.Spaces.Select(s => new { s.Id, s.Name }),
            media = app.Options.Safe ? new List<string>() : MediaLibrary.Urls(app.Store.Data, Space.Background),
            scene = app.Options.Safe ? null : app.Scenes.ForBackground(app.Store.Data, Space.Background),
            safe = app.Options.Safe,
            language = app.Store.Data.Settings.Language,
            defaultStyles = app.Store.Data.Settings.DefaultStyles,
            saver = app.SaverActive,
            windowed = app.Options.Windowed,
            doubleClickTime = SystemInformation.DoubleClickTime,
            transition = pendingTransition,
            handoff = pendingHandoff,
        });
        pendingTransition = null;
        pendingHandoff = null;
    }

    private void Send(object message)
    {
        if (!ready || Lost || IsDisposed || web.IsDisposed || web.CoreWebView2 == null) return;
        try { web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, StateStore.Json)); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or COMException)
        {
            // The browser view is gone: say so once and let the app build a new desktop.
            Log.Error("PostWebMessage (desktop replaced)", ex);
            Lost = true;
            ready = false;
            app.DesktopLost(this);
        }
        catch (Exception ex) { Log.Error("PostWebMessage", ex); }
    }

    private void Toast(string message) => Send(new { type = "toast", message });

    // ---- messages from the page ------------------------------------------------------------

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement msg;
        try { msg = JsonDocument.Parse(e.WebMessageAsJson).RootElement; }
        catch { return; }
        string type = msg.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";

        try
        {
            switch (type)
            {
                case "sceneError":
                    app.Scenes.ReportError(msg.TryGetProperty("key", out var sk) ? sk.GetString() ?? "" : "", msg.TryGetProperty("message", out var sm) ? sm.GetString() ?? "" : "");
                    break;
                case "spaceShown":
                    SpaceShown?.Invoke(this, EventArgs.Empty);
                    break;
                case "externalDrag":
                    ShowDropCatcher();
                    break;
                // Tests only: is the catcher what Windows finds under the middle of the desktop?
                case "testCatcher" when Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1":
                {
                    ShowDropCatcher();
                    catcherTestUntil = DateTime.UtcNow.AddSeconds(3);
                    var mid = PointToScreen(new Point(ClientSize.Width / 2, ClientSize.Height / 2));
                    IntPtr hit = Win32.WindowFromPoint(mid);
                    Log.Info($"Catcher test: shown={dropCatcher.Shown} catcher=0x{dropCatcher.Handle:X} hit=0x{hit:X} parent=0x{Win32.GetParent(hit):X} this=0x{Handle:X}");
                    break;
                }
                case "droppedFiles":
                    DroppedOnPage(msg, e);
                    break;
                case "handoffReady":
                    HandoffReady?.Invoke(this, EventArgs.Empty);
                    break;
                case "ready":
                    ready = true;
                    StartWatching();
                    SendState();
                    _ = RefreshItems();
                    break;
                case "open":
                    foreach (var path in Paths(msg)) ShellOps.Open(path, Handle);
                    break;
                case "properties":
                    foreach (var path in Paths(msg).Take(1)) ShellOps.Properties(path, Handle);
                    break;
                case "menu":
                    ShowMenu(Names(msg), Point(msg), msg.TryGetProperty("extended", out var ext) && ext.GetBoolean());
                    break;
                case "rename":
                {
                    string oldName = msg.GetProperty("name").GetString()!, newName = msg.GetProperty("newName").GetString()!;
                    string result = ShellOps.Rename(Folder, oldName, newName);
                    app.Layout.ItemRenamed(Space, oldName, result);
                    break;
                }
                case "delete":
                    ShellOps.Delete(Paths(msg), msg.TryGetProperty("permanent", out var p) && p.GetBoolean(), Handle);
                    break;
                case "copy":
                    ShellOps.SetClipboard(Paths(msg), msg.TryGetProperty("cut", out var c) && c.GetBoolean());
                    break;
                case "paste":
                    ShellOps.Paste(Folder, Handle);
                    break;
                case "newFolder": // from the keyboard: no point, the page picks the first free cell
                    NewFolder(msg.TryGetProperty("x", out _) ? Point(msg) : null);
                    break;
                case "positions":
                    app.Layout.SetPositions(Space, msg.GetProperty("positions"));
                    break;
                case "moveToSpace":
                    MoveToSpace(msg);
                    break;
                case "cells":
                    app.Layout.SetCells(Space, msg.GetProperty("id").GetString() ?? "", msg.GetProperty("cells"));
                    break;
                case "container":
                    app.Layout.MoveToContainer(Space, Names(msg), msg.GetProperty("containerId").GetString(),
                        msg.TryGetProperty("index", out var i) ? i.GetInt32() : -1,
                        msg.TryGetProperty("cell", out var cell) && cell.ValueKind == JsonValueKind.Array ? [cell[0].GetInt32(), cell[1].GetInt32()] : null);
                    break;
                case "icons":
                    app.Layout.SetIconOptions(Space, msg);
                    break;
                case "refresh":
                    _ = RefreshItems();
                    break;
                case "shareStyle":
                    app.Layout.ShareStyle(Space, msg.GetProperty("id").GetString() ?? "", msg.GetProperty("scope").GetString() ?? "");
                    break;
                case "containerMenu":
                {
                    var menuFor = Space.Containers.FirstOrDefault(x => x.Id == msg.GetProperty("id").GetString());
                    if (menuFor != null) shellMenu.ShowPlain(Handle, app.Menus.Container(this, menuFor), Point(msg));
                    break;
                }
                case "containerBounds":
                    app.Layout.SetContainerBounds(Space, msg);
                    break;
                case "containerStyle":
                    app.Layout.SetContainerStyle(Space, msg);
                    break;
                case "containerDock":
                    app.Layout.SetContainerDock(Space, msg);
                    break;
                case "widgetOptions":
                    app.Layout.SetWidgetOptions(Space, msg, this);
                    break;
                case "audioSpectrum":
                    app.Spectrum.Subscribe(this, msg.TryGetProperty("on", out var spectrumOn) && spectrumOn.ValueKind == JsonValueKind.True);
                    break;
                case "widgetSubscribe":
                    app.Widgets.Subscribe(this,
                        msg.TryGetProperty("system", out var sys) && sys.ValueKind == JsonValueKind.Number ? sys.GetInt32() : 0,
                        msg.TryGetProperty("media", out var med) && med.ValueKind == JsonValueKind.True,
                        msg.TryGetProperty("metrics", out var mets) && mets.ValueKind == JsonValueKind.Array
                            ? mets.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Take(32).ToList()
                            : null,
                        msg.TryGetProperty("level", out var lvl) && lvl.ValueKind == JsonValueKind.True);
                    break;
                case "mediaControl":
                    app.Widgets.Control(msg.GetProperty("action").GetString() ?? "");
                    break;
                case "mediaVolume":
                    if (msg.TryGetProperty("value", out var vol) && vol.ValueKind == JsonValueKind.Number) app.Widgets.SetVolume(vol.GetDouble());
                    break;
                case "containerName":
                {
                    string name = msg.GetProperty("name").GetString()?.Trim() ?? "";
                    if (name.Length > 0) app.Layout.UpdateContainer(Space, msg.GetProperty("id").GetString()!, z => z.Name = name[..Math.Min(name.Length, 80)]);
                    break;
                }
                case "devOverview" when Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1":
                    app.ShowOverview();
                    break;
                case "pageError":
                    Log.Info($"Page error ({(msg.TryGetProperty("page", out var pg) ? pg.GetString() : "?")}): {(msg.TryGetProperty("text", out var tx) ? tx.GetString() : "")}");
                    break;
                case "regions":
                    regions = DropRegions.Parse(msg);
                    break;
                case "dragState":
                    draggingNames = msg.GetProperty("active").GetBoolean() ? Names(msg).ToList() : new();
                    dragOutTimer.Enabled = draggingNames.Count > 0;
                    break;
                case "moveInto":
                {
                    string target = ShellItems.PathOf(Folder, msg.GetProperty("target").GetString()!);
                    bool copy = msg.TryGetProperty("copy", out var cp) && cp.GetBoolean();
                    if (Directory.Exists(target)) ShellOps.Transfer(Paths(msg), target, move: !copy, Handle);
                    break;
                }
                case "devDrop" when Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1":
                    DevDrop(msg);
                    break;
                // Tests only (PROSTIR_DEVTOOLS=1): what the Win+Tab hook reports, without pressing keys.
                case "testWinTab" when Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1":
                    app.SimulateWinTab(msg.TryGetProperty("delta", out var d) ? d.GetInt32() : 0);
                    break;
                case "cycle":
                    app.Cycle(this, msg.GetProperty("delta").GetInt32());
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Message {type}", ex);
            Toast(ex.Message);
        }
    }

    private IEnumerable<string> Names(JsonElement msg) =>
        msg.TryGetProperty("names", out var names) ? names.EnumerateArray().Select(n => n.GetString()!).Where(n => n != null) : [];

    private List<string> Paths(JsonElement msg) => Names(msg).Select(n => ShellItems.PathOf(Folder, n)).ToList();

    /// <summary>Page coordinates (CSS px) → screen pixels.</summary>
    private Point Point(JsonElement msg)
    {
        if (!msg.TryGetProperty("x", out var x) || !msg.TryGetProperty("y", out var y)) return Cursor.Position;
        double scale = DeviceDpi / 96.0;
        return web.PointToScreen(new Point((int)(x.GetDouble() * scale), (int)(y.GetDouble() * scale)));
    }

    // ---- zones and bars ----------------------------------------------------------------------

    /// <summary>Screen pixels → fractions of this display's work area.</summary>
    private PointF Fraction(Point screen)
    {
        var css = ToCss(screen);
        float scale = DeviceDpi / 96f;
        return new PointF(css.X / (web.Width / scale), css.Y / (web.Height / scale));
    }

    /// <summary>Adds a widget where the menu was opened (its top-left corner at the cursor).</summary>
    public void CreateWidgetAtCursor(string type)
    {
        var at = Fraction(Cursor.Position);
        float scale = DeviceDpi / 96f;
        app.Layout.CreateWidget(Space, type, at.X, at.Y, new Size((int)(web.Width / scale), (int)(web.Height / scale)));
    }

    public void EditWidget(string id) => Send(new { type = "editWidget", id });

    /// <summary>Data for widgets (WidgetFeeds).</summary>
    public void Push(object message) => Send(message);

    private bool widgetsHidden;

    /// <summary>Widgets stop updating while nobody can see them (a maximized or full-screen window on this display).</summary>
    private bool? saver;

    /// <summary>Power saver on or off (see ProstirApp.SaverActive); sent again when the page reloads.</summary>
    public void SetSaver(bool on)
    {
        if (saver == on) return;
        saver = on;
        Send(new { type = "saver", on });
    }

    public void SetWidgetsHidden(bool hidden)
    {
        if (hidden == widgetsHidden) return;
        widgetsHidden = hidden;
        Send(new { type = "widgetsHidden", hidden });
    }

    public void CreateContainerAtCursor(string kind)
    {
        var at = Fraction(Cursor.Position);
        var c = app.Layout.CreateContainer(Space, kind, at.X, at.Y);
        BeginContainerRename(c.Id);
    }

    public void BeginContainerRename(string id) => Send(new { type = "renameContainer", id });

    public void EditContainerStyle(string id) => Send(new { type = "editContainerStyle", id });

    /// <summary>
    /// Files dragged onto another space (the dock, or the desktop of another display) move to that
    /// space's folder; on another display they appear where they were released.
    /// </summary>
    private void MoveToSpace(JsonElement msg)
    {
        crossTarget = null;
        if (app.Store.Find(msg.GetProperty("spaceId").GetString() ?? "") is not { } toSpace || toSpace.Id == Space.Id) return;
        string targetFolder = app.Store.Folder(toSpace);
        Directory.CreateDirectory(targetFolder);
        var names = Names(msg).Where(n => !LayoutService.IsSeparator(n)).ToList();
        if (names.Count == 0) return;
        bool copy = msg.TryGetProperty("copy", out var copyFlag) && copyFlag.GetBoolean();
        var shown = app.Windows.FirstOrDefault(w => w.Space.Id == toSpace.Id && msg.TryGetProperty("atPointer", out var p) && p.GetBoolean());
        if (shown != null) shown.DropArrived(shown.ToCss(Cursor.Position), null, null); // place them where released
        bool ok = ShellOps.Transfer(names.Select(n => Path.Combine(Folder, n)), targetFolder, move: !copy, Handle);
        var gone = names.Where(n => !File.Exists(Path.Combine(Folder, n)) && !Directory.Exists(Path.Combine(Folder, n))).ToList();
        if (gone.Count > 0) app.Layout.Forget(Space, gone);
        Log.Info($"Move to space {toSpace.Name}: {names.Count} item(s), ok={ok}, left the source: {gone.Count}");
        if (ok) Toast(string.Format(app.Text(copy ? "copiedToSpace" : "movedToSpace"), names.Count, toSpace.Name));
        app.RefreshAll();
    }

    public void DeleteContainer(string id)
    {
        var c = Space.Containers.FirstOrDefault(x => x.Id == id);
        if (c == null) return;
        var bounds = new { x = c.X, y = c.Y };
        var names = app.Layout.DeleteContainer(Space, id);
        if (names.Count > 0) Send(new { type = "placeNear", names, fx = bounds.x, fy = bounds.y });
    }

    // ---- drag and drop -----------------------------------------------------------------------

    /// <summary>Screen pixels → page coordinates (CSS px).</summary>
    public PointF ToCss(Point screen)
    {
        var local = web.PointToClient(screen);
        float scale = DeviceDpi / 96f;
        return new PointF(local.X / scale, local.Y / scale);
    }

    public DropRegion HitTest(PointF css, string[]? exclude) => regions.Hit(css, exclude?.Select(Path.GetFileName).OfType<string>());

    public void DropHover(DropRegion? region, uint effect)
    {
        if (region is not { } r) { Send(new { type = "dropHover", x = -1 }); return; }
        Send(new { type = "dropHover", kind = r.Kind, name = r.Name, containerId = r.ContainerId, effect });
    }

    /// <summary>Tells the page where files dropped from outside should appear when they arrive.</summary>
    public void DropArrived(PointF css, string? containerId, string[]? names) =>
        Send(new { type = "dropPending", x = css.X, y = css.Y, containerId, names });

    public void Notify(string message) => Toast(message);

    // ---- drags from other programs -----------------------------------------------------------

    private DateTime catcherTestUntil;

    private void ShowDropCatcher()
    {
        if (IsDisposed || dropTarget.InDrag) return;
        dropCatcher.Show();
        catcherTimer.Start();
    }

    /// <summary>The drag left the desktop or ended: the page gets the mouse back.</summary>
    public void DropEnded()
    {
        dropCatcher.Hide();
        catcherTimer.Stop();
    }

    private void CheckDropCatcher()
    {
        if (!dropCatcher.Shown) { catcherTimer.Stop(); return; }
        if (DateTime.UtcNow < catcherTestUntil) return;
        // No drag over us any more (it ended before OLE found the catcher, or was cancelled).
        bool buttons = MouseButtons != MouseButtons.None;
        if (!dropTarget.InDrag && (!buttons || DateTime.UtcNow - dropCatcher.ShownAt > TimeSpan.FromSeconds(3))) DropEnded();
    }

    /// <summary>
    /// The drop reached the page before the catcher was up (a very quick drag): the files come as
    /// WebView2 file objects with their paths; copy them like a drop on the desktop.
    /// </summary>
    private void DroppedOnPage(JsonElement msg, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var paths = e.AdditionalObjects?.OfType<CoreWebView2File>().Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToList() ?? [];
        Log.Info($"Drop on the page itself: {paths.Count} file(s)");
        if (paths.Count == 0) return;
        if (paths.All(p => string.Equals(Path.GetDirectoryName(p)?.TrimEnd('\\'), Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) return;
        var css = new PointF((float)msg.GetProperty("x").GetDouble(), (float)msg.GetProperty("y").GetDouble());
        DropArrived(css, null, null);
        ShellOps.Transfer(paths, Folder, move: false, Handle);
    }

    public string UiText(string key) => app.Text(key);

    /// <summary>
    /// An icon drag inside the page that reaches another window (Explorer, the taskbar, another
    /// display) becomes a real Shell drag, so files can be dropped anywhere Windows accepts them.
    /// </summary>
    private void CheckDragOut()
    {
        if (draggingNames.Count == 0 || (MouseButtons & MouseButtons.Left) == 0) { dragOutTimer.Stop(); return; }
        var cursor = Cursor.Position;
        IntPtr under = Win32.WindowFromPoint(cursor);
        bool Inside(DesktopWindow w) => under == w.Handle || Win32.IsChild(w.Handle, under) || Win32.GetAncestor(under, Win32.GA_ROOT) == w.Handle;
        if (under == IntPtr.Zero || Inside(this)) { SetCrossTarget(null); return; }
        // Over the desktop of another display: Prostir+ moves the files itself when the button is
        // released there (the page keeps the pointer), no Shell drag needed.
        var other = app.Windows.FirstOrDefault(w => w != this && !w.IsDisposed && Inside(w));
        if (other != null && other.Space.Id == Space.Id) { SetCrossTarget(null); return; } // the same space: nothing to move
        if (other != null) { SetCrossTarget(other); return; }
        SetCrossTarget(null);

        dragOutTimer.Stop();
        var names = draggingNames;
        draggingNames = new();
        Send(new { type = "cancelDrag" });
        BeginInvoke(() => StartDragOut(names));
    }

    private DesktopWindow? crossTarget;

    private void SetCrossTarget(DesktopWindow? target)
    {
        if (target == crossTarget) return;
        crossTarget = target;
        Send(target == null
            ? new { type = "crossTarget", spaceId = (string?)null, name = (string?)null }
            : new { type = "crossTarget", spaceId = (string?)target.Space.Id, name = (string?)target.Space.Name });
    }

    private void StartDragOut(List<string> names)
    {
        try
        {
            using var binding = ShellBinding.Open(Folder);
            var children = binding.Children(names.Select(n => ShellItems.PathOf(Folder, n)));
            var data = binding.UIObject<System.Runtime.InteropServices.ComTypes.IDataObject>(Handle, children);
            if (data == null) return;
            try
            {
                Ole.SHDoDragDrop(Handle, data, IntPtr.Zero, Ole.DROPEFFECT_COPY | Ole.DROPEFFECT_MOVE | Ole.DROPEFFECT_LINK, out uint effect);
                Log.Info($"Drag out of {names.Count} item(s): effect={effect}");
            }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(data); }
        }
        catch (Exception ex)
        {
            Log.Error("Drag out", ex);
            Toast(ex.Message);
        }
    }

    /// <summary>
    /// Development check of the native drop path without moving the real mouse: builds a Shell
    /// data object for files and runs it through the same IDropTarget that OLE calls.
    /// </summary>
    private void DevDrop(JsonElement msg)
    {
        var paths = msg.GetProperty("paths").EnumerateArray().Select(p => p.GetString()!).ToList();
        // "late": like 7-Zip, the offered paths do not exist until the button is released; the files
        // in "lateFrom" are copied to them just before Drop.
        var lateFrom = msg.TryGetProperty("lateFrom", out var lf) ? lf.EnumerateArray().Select(p => p.GetString()!).ToList() : null;
        System.Runtime.InteropServices.ComTypes.IDataObject data;
        if (lateFrom != null)
        {
            var files = new System.Collections.Specialized.StringCollection();
            files.AddRange(paths.ToArray());
            var managed = new DataObject();
            managed.SetFileDropList(files);
            data = managed;
        }
        else
        {
            string parent = Path.GetDirectoryName(paths[0])!;
            using var binding = ShellBinding.Open(parent);
            data = binding.UIObject<System.Runtime.InteropServices.ComTypes.IDataObject>(Handle, binding.Children(paths))
                ?? throw new InvalidOperationException("No data object");
        }
        var screen = Point(msg);
        var pt = new POINTL { X = screen.X, Y = screen.Y };
        uint keys = Ole.MK_LBUTTON | (msg.TryGetProperty("ctrl", out var c) && c.GetBoolean() ? Ole.MK_CONTROL : 0);
        uint effect = Ole.DROPEFFECT_COPY | Ole.DROPEFFECT_MOVE | Ole.DROPEFFECT_LINK;
        dropTarget.DragEnter(data, keys, pt, ref effect);
        effect = Ole.DROPEFFECT_COPY | Ole.DROPEFFECT_MOVE | Ole.DROPEFFECT_LINK;
        dropTarget.DragOver(keys, pt, ref effect);
        if (lateFrom != null)
            for (int i = 0; i < lateFrom.Count && i < paths.Count; i++) { Directory.CreateDirectory(Path.GetDirectoryName(paths[i])!); File.Copy(lateFrom[i], paths[i], true); }
        effect = Ole.DROPEFFECT_COPY | Ole.DROPEFFECT_MOVE | Ole.DROPEFFECT_LINK;
        dropTarget.Drop(data, keys & ~Ole.MK_LBUTTON, pt, ref effect);
        Log.Info($"DevDrop result effect={effect}");
        if (System.Runtime.InteropServices.Marshal.IsComObject(data)) System.Runtime.InteropServices.Marshal.ReleaseComObject(data);
    }

    private void NewFolder(Point? screen)
    {
        string name = ShellOps.NewFolder(Folder, app.Text("newFolder"));
        if (screen is not { } at)
        {
            Send(new { type = "created", name, rename = true });
            return;
        }
        var local = web.PointToClient(at);
        double scale = DeviceDpi / 96.0;
        Send(new { type = "created", name, rename = true, x = local.X / scale, y = local.Y / scale });
    }

    // ---- context menu ----------------------------------------------------------------------

    private string? pendingRename;

    private void ShowMenu(IEnumerable<string> names, Point screen, bool extended)
    {
        var list = names.ToList();
        if (list.Count > 0)
        {
            pendingRename = list[0];
            var paths = list.Select(n => ShellItems.PathOf(Folder, n)).ToList();
            shellMenu.DeleteItem = (app.Text("deleteItem"),
                () => ShellOps.Delete(paths, (Control.ModifierKeys & Keys.Shift) != 0, Handle));
            var extras = new List<MenuEntry>();
            var container = Space.Containers.FirstOrDefault(c => c.Items.Contains(list[0], StringComparer.OrdinalIgnoreCase));
            if (container != null)
                extras.Add(new MenuEntry(app.Text(container.Kind == "bar" ? "removeFromBar" : "removeFromZone"),
                    () => app.Layout.MoveToContainer(Space, list, null, -1)));
            else
            {
                var at = Fraction(screen);
                extras.Add(new MenuEntry(app.Text("groupInto"), Children:
                [
                    new(app.Text("intoZone"), () => app.Layout.CreateContainer(Space, "zone", at.X, at.Y, list)),
                    new(app.Text("intoBar"), () => app.Layout.CreateContainer(Space, "bar", at.X, at.Y, list)),
                ]));
            }
            shellMenu.ShowForItems(Handle, Folder, paths, screen, extended, extras);
        }
        else
        {
            shellMenu.ShowForBackground(Handle, Folder, screen, extended, app.Menus.ViewAndSort(this, screen), app.Menus.SpaceEntries(this));
        }
    }

    private bool HandleShellVerb(string verb)
    {
        switch (verb.ToLowerInvariant())
        {
            case "rename":
                if (pendingRename != null) Send(new { type = "beginRename", name = pendingRename });
                return true;
            case "newfolder":
                NewFolder(Cursor.Position);
                return true;
            default:
                return false;
        }
    }

    // ---- icons -----------------------------------------------------------------------------

    private bool playbackPaused;

    /// <summary>
    /// Saves a small picture of this desktop (background, icons, zones — never other programs'
    /// windows) for the overview. Returns quickly if the page is not ready.
    /// </summary>
    public async Task CapturePreview()
    {
        if (!ready || IsDisposed || web.CoreWebView2 == null) return;
        string spaceId = Space.Id; // the space may change while the picture is being taken
        try
        {
            using var png = new MemoryStream();
            var capture = web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
            if (await Task.WhenAny(capture, Task.Delay(1500)) != capture) { Log.Info("Preview capture timed out"); return; }
            await capture;
            png.Position = 0;
            using var full = Image.FromStream(png);
            // Big enough to stand in for the desktop for a moment after the overview zooms into it.
            int width = Math.Min(full.Width, 1600);
            int height = Math.Max(1, full.Height * width / Math.Max(1, full.Width));
            using var small = new Bitmap(width, height);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(full, 0, 0, width, height);
            }
            string file = app.PreviewFile(spaceId);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var jpeg = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
            using (var quality = new System.Drawing.Imaging.EncoderParameters(1))
            {
                quality.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                small.Save(file + ".tmp", jpeg, quality);
            }
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(file + ".tmp", file, overwrite: true); break; }
                catch (IOException) when (attempt < 3) { await Task.Delay(150); } // briefly read by a page
                catch (UnauthorizedAccessException) when (attempt < 3) { await Task.Delay(150); }
            }
        }
        catch (Exception ex) { Log.Error("Preview capture", ex); }
    }

    /// <summary>Pauses video and slideshow backgrounds (covered by a full-screen window, battery, ...).</summary>
    public void SetPlaybackPaused(bool paused)
    {
        if (paused == playbackPaused) return;
        playbackPaused = paused;
        Send(new { type = "playback", paused, smooth = true });
    }

    private async void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (e.Request.Uri.StartsWith($"https://{MediaLibrary.Host}/", StringComparison.OrdinalIgnoreCase))
        {
            await MediaServer.Serve(app, e);
            return;
        }
        var deferral = e.GetDeferral();
        try
        {
            // https://icons.prostir.local/<spaceId>/<file name>?s=<pixels>&v=<stamp>
            var uri = new Uri(e.Request.Uri);
            var parts = uri.AbsolutePath.Split('/', 3, StringSplitOptions.RemoveEmptyEntries);
            var space = parts.Length == 2 ? app.Store.Find(parts[0]) : null;
            byte[]? png = null;
            if (space != null)
            {
                string path = ShellItems.PathOf(app.Store.Folder(space), Uri.UnescapeDataString(parts[1]));
                int size = int.TryParse(System.Web.HttpUtility.ParseQueryString(uri.Query)["s"], out var s) ? s : 96;
                png = await app.Icons.GetPngAsync(path, size);
            }
            var env = await app.WebEnvironment();
            e.Response = png == null
                ? env.CreateWebResourceResponse(null, 404, "Not Found", "")
                : env.CreateWebResourceResponse(new MemoryStream(png), 200, "OK", "Content-Type: image/png\r\nCache-Control: max-age=31536000, immutable");
        }
        catch (Exception ex)
        {
            Log.Error("Icon request", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 on the desktop must not tear Prostir+ off the screen. In windowed (test) mode,
        // closing a window ends the app.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (app.Options.Windowed) BeginInvoke(app.Exit);
            return;
        }
        base.OnFormClosing(e);
    }

    private static void Quietly(Action release)
    {
        try { release(); }
        catch (Exception ex) { Log.Info($"Releasing a lost desktop: {ex.GetType().Name}: {ex.Message}"); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // A desktop whose window died with Explorer is disposed half-broken: one part that fails
            // to let go (the browser view throws) must not stop the rest, nor the new desktop after it.
            Quietly(() => app.Widgets.Forget(this));
            Quietly(() => app.Spectrum.Forget(this));
            Quietly(() => watcher?.Dispose());
            Quietly(dragOutTimer.Dispose);
            Quietly(dropTarget.Dispose);
            Quietly(catcherTimer.Dispose);
            Quietly(dropCatcher.Dispose);
            Quietly(web.Dispose);
        }
        try { base.Dispose(disposing); }
        catch (Exception ex) { Log.Error("Dispose desktop", ex); }
    }
}
