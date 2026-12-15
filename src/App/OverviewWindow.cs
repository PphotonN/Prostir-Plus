using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Prostir.Core;
using Prostir.Desktop;
using Prostir.Interop;

namespace Prostir.App;

/// <summary>
/// Full-screen overview of all spaces on one display: saved pictures (never live scenes, never
/// other programs' windows), switch, create, reorder by dragging. Escape or a click elsewhere closes it.
/// Made ahead of time (<see cref="Warm"/>): the browser and the page are loaded while it is hidden,
/// so Win+Tab only has to show it. Each one is used once; Prostir+ then prepares the next.
/// </summary>
internal sealed class OverviewWindow : Form
{
    private readonly ProstirApp app;
    private DesktopWindow target = null!;
    private readonly WebView2 web = new() { Dock = DockStyle.Fill };
    private bool ready, closing, cycled, opened;
    private readonly List<object> pending = new(); // Win+Tab steps that came before the page was ready
    private Task? warming;

    public OverviewWindow(ProstirApp app)
    {
        this.app = app;
        Text = app.Text("overview");
        Icon = AppIcon.Window();
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(0x11, 0x12, 0x16);
        Controls.Add(web);
        KeyPreview = true;
    }

    public DesktopWindow Target => target;

    /// <summary>Loads the browser and the page without showing anything.</summary>
    public Task Warm() => warming ??= WarmCore();

    private async Task WarmCore()
    {
        try
        {
            CreateControl(); // window handles exist; the form stays hidden
            web.DefaultBackgroundColor = BackColor;
            await web.EnsureCoreWebView2Async(await app.WebEnvironment());
            var core = web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1";
            web.AllowExternalDrop = false;
            core.SetVirtualHostNameToFolderMapping(DesktopWindow.AppHost, app.UiFolder, CoreWebView2HostResourceAccessKind.Deny);
            core.AddWebResourceRequestedFilter($"https://{MediaLibrary.Host}/*", CoreWebView2WebResourceContext.Image);
            core.WebResourceRequested += async (_, a) => await MediaServer.Serve(app, a);
            core.NavigationStarting += (_, a) => { if (!a.Uri.StartsWith($"https://{DesktopWindow.AppHost}/", StringComparison.OrdinalIgnoreCase)) a.Cancel = true; };
            core.NewWindowRequested += (_, a) => a.Handled = true;
            core.WebMessageReceived += OnMessage;
            core.Navigate($"https://{DesktopWindow.AppHost}/overview.html");
        }
        catch (Exception ex)
        {
            Log.Error("Overview", ex);
        }
    }

    /// <summary>Shows the overview over a display: at once when warmed up, else as soon as the page loads.</summary>
    public void Open(DesktopWindow desktop)
    {
        target = desktop;
        opened = true;
        // In windowed (test) mode the overview covers the test window, not the whole screen.
        Bounds = app.Options.Windowed ? desktop.RectangleToScreen(desktop.ClientRectangle) : desktop.Display.Bounds;
        _ = Warm();
        desktop.Prefetch(app.Store.Data.Spaces);
        SendState(); // the page draws the cards while the window appears
        Show();
    }

    /// <summary>A full-screen overlay, not an app window: kept out of the taskbar and Alt+Tab.</summary>
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Win32.SetForegroundWindow(Handle); // opened from a hotkey: take the keyboard so Esc and arrows work
        Activate();
        web.Focus();
    }

    // Clicking another window (or Alt+Tab) closes the overview without changing anything.
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (ready && !closing) BeginInvoke(Close);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        closing = true;
        base.OnFormClosing(e);
    }

    public void SendState()
    {
        if (!ready || IsDisposed || !opened) return;
        var shown = app.Windows.GroupBy(w => w.Space.Id).ToDictionary(g => g.Key, g => g.Select(w => w.Display.Number).Order().ToList());
        // Where the desktop is inside this window (it leaves out the taskbar): the chosen card grows
        // to exactly that rectangle, so the desktop can take over the picture without a jump.
        var outer = Bounds;
        var inner = app.Options.Windowed ? outer : target.Display.WorkArea;
        Send(new
        {
            type = "state",
            spaces = app.Store.Data.Spaces.Select(s =>
            {
                return new
                {
                    s.Id,
                    s.Name,
                    s.Background,
                    preview = PreviewUrl(s.Id),
                    shownOn = shown.GetValueOrDefault(s.Id) ?? new List<int>(),
                };
            }),
            current = target.Space.Id,
            display = target.Display.Number,
            displays = app.Windows.Count,
            winTab = app.WinTabActive,
            area = new
            {
                x = (inner.X - outer.X) / (double)Math.Max(1, outer.Width),
                y = (inner.Y - outer.Y) / (double)Math.Max(1, outer.Height),
                w = inner.Width / (double)Math.Max(1, outer.Width),
                h = inner.Height / (double)Math.Max(1, outer.Height),
                ratio = inner.Width / (double)Math.Max(1, inner.Height),
            },
            language = app.Store.Data.Settings.Language,
        });
    }

    private string? PreviewUrl(string id)
    {
        var file = app.PreviewFile(id);
        return File.Exists(file) ? $"https://{MediaLibrary.Host}/preview/{id}?v={File.GetLastWriteTimeUtc(file).Ticks:x}" : null;
    }

    private Task spaceShown = Task.CompletedTask;

    /// <summary>
    /// Closes once the desktop underneath can take over: with a preview picture, as soon as the
    /// desktop shows the same picture full screen (it then fades into the live space itself);
    /// without one, once the desktop shows the new space.
    /// </summary>
    private async Task CloseSoon()
    {
        await Task.WhenAny(spaceShown, Task.Delay(450));
        await Task.Delay(16); // one more frame on screen
        if (!IsDisposed) Close();
    }

    /// <summary>Win held, Tab pressed again: the choice moves (Shift+Tab: back).</summary>
    public void Cycle(int delta)
    {
        cycled = true;
        Post(new { type = "cycle", delta });
    }

    /// <summary>Win released: after Tabs that moved the choice, switch to it; after one Win+Tab the overview stays.</summary>
    public void WinReleased()
    {
        if (cycled) Post(new { type = "commit" });
        cycled = false;
    }

    private void Post(object message)
    {
        if (ready) Send(message);
        else pending.Add(message);
    }

    private void Send(object message)
    {
        if (!ready || IsDisposed || web.CoreWebView2 == null) return;
        try { web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, StateStore.Json)); }
        catch (Exception ex) { Log.Error("PostWebMessage", ex); }
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement msg;
        try { msg = JsonDocument.Parse(e.WebMessageAsJson).RootElement; }
        catch { return; }
        string type = msg.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
        string id = msg.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        try
        {
            switch (type)
            {
                case "ready":
                    ready = true;
                    SendState();
                    if (opened) web.Focus();
                    foreach (var m in pending) Send(m);
                    pending.Clear();
                    break;
                case "switch" when app.Store.Find(id) is { } space:
                    // Sent when the chosen card starts growing: the desktop underneath switches during
                    // the zoom, and the overview leaves once both are done, so closing reveals no jump.
                    closing = true;
                    string? picture = PreviewUrl(space.Id);
                    var shown = new TaskCompletionSource();
                    void OnShown(object? s, EventArgs a) => shown.TrySetResult();
                    if (picture != null) target.HandoffReady += OnShown; else target.SpaceShown += OnShown;
                    spaceShown = shown.Task.ContinueWith(_ => { target.HandoffReady -= OnShown; target.SpaceShown -= OnShown; },
                        TaskScheduler.FromCurrentSynchronizationContext());
                    if (!target.IsDisposed) app.Switch(target, space, capture: false, transition: picture != null ? "handoff" : "cut", handoff: picture);
                    break;
                case "zoomed":
                    _ = CloseSoon();
                    break;
                case "create":
                    closing = true;
                    var created = app.CreateSpace();
                    if (!target.IsDisposed) app.Switch(target, created);
                    Close();
                    break;
                case "moveTo" when app.Store.Find(id) is { } space:
                    app.MoveSpaceTo(space, msg.GetProperty("index").GetInt32());
                    break;
                case "settings":
                    closing = true;
                    Close();
                    app.OpenSettings(string.IsNullOrEmpty(id) ? null : id);
                    break;
                case "close":
                    Close();
                    break;
                case "taskView":
                    closing = true;
                    Close();
                    WinTabHook.OpenTaskView();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Overview message {type}", ex);
        }
    }
}
