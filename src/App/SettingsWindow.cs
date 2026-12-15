using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;
using Prostir.Core;
using Prostir.Desktop;

namespace Prostir.App;

/// <summary>
/// Personalization and settings, laid out like Windows 11 Settings: spaces on the left, pages for
/// background, icons, zones, displays and app options. Changes apply to the desktop at once.
/// </summary>
internal sealed class SettingsWindow : Form
{
    private readonly ProstirApp app;
    private readonly WebView2 web = new() { Dock = DockStyle.Fill };
    private bool ready;
    private (string? space, string? page) pendingSelect;

    public SettingsWindow(ProstirApp app)
    {
        this.app = app;
        Text = app.Text("settingsTitle");
        Icon = AppIcon.Window();
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = LogicalToDeviceUnits(new Size(860, 560));
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        var wanted = LogicalToDeviceUnits(new Size(1100, 760));
        Size = new Size(Math.Min(wanted.Width, area.Width * 9 / 10), Math.Min(wanted.Height, area.Height * 9 / 10));
        BackColor = Dark ? Color.FromArgb(0x20, 0x20, 0x20) : Color.FromArgb(0xf3, 0xf3, 0xf3);
        Controls.Add(web);
    }

    private static bool Dark
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
    }

    public void Open(string? spaceId, string? page)
    {
        pendingSelect = (spaceId, page);
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (ready) SendSelect();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Title bar in the app's colours (Windows 11), dark when Windows apps are dark.
        int dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        int caption = ColorTranslator.ToWin32(BackColor);
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            web.DefaultBackgroundColor = BackColor;
            await web.EnsureCoreWebView2Async(await app.WebEnvironment());
            var core = web.CoreWebView2;
            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1";
            web.AllowExternalDrop = false;
            core.SetVirtualHostNameToFolderMapping(DesktopWindow.AppHost, app.UiFolder, CoreWebView2HostResourceAccessKind.Deny);
            core.AddWebResourceRequestedFilter($"https://{MediaLibrary.Host}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += async (_, a) => await MediaServer.Serve(app, a);
            core.NavigationStarting += (_, a) => { if (!a.Uri.StartsWith($"https://{DesktopWindow.AppHost}/", StringComparison.OrdinalIgnoreCase)) a.Cancel = true; };
            core.NewWindowRequested += (_, a) => a.Handled = true;
            core.WebMessageReceived += OnMessage;
            core.Navigate($"https://{DesktopWindow.AppHost}/settings.html");
        }
        catch (Exception ex)
        {
            Log.Error("Settings window", ex);
            Close();
        }
    }

    // ---- state -------------------------------------------------------------------------------

    public void SendState()
    {
        if (!ready || IsDisposed) return;
        var data = app.Store.Data;
        var shown = app.Windows.GroupBy(w => w.Space.Id).ToDictionary(g => g.Key, g => g.Select(w => w.Display.Number).Order().ToList());
        Send(new
        {
            type = "state",
            spaces = data.Spaces.Select(s => new
            {
                s.Id,
                s.Name,
                s.Background,
                s.Appearance,
                s.Icons,
                zones = s.Containers.Count(c => c.Kind == "zone"),
                bars = s.Containers.Count(c => c.Kind == "bar"),
                folder = app.Store.Folder(s),
                items = app.MovableItems(app.Store.Folder(s)).Count,
                shownOn = shown.GetValueOrDefault(s.Id) ?? new List<int>(),
                media = app.Options.Safe ? new List<string>() : MediaLibrary.Urls(data, s.Background),
                scene = app.Options.Safe ? null : app.Scenes.ForBackground(data, s.Background),
            }),
            archived = data.ArchivedSpaces.Select(s => new { s.Id, s.Name }),
            recents = BackgroundChoices.ForPage(data),
            scenes = app.Scenes.All.Select(app.Scenes.Describe),
            sceneFolder = app.Scenes.UserRoot,
            displays = app.Windows.OrderBy(w => w.Display.Number).Select(w => new
            {
                id = w.Display.Id,
                number = w.Display.Number,
                name = w.Display.Name,
                primary = w.Display.Primary,
                width = w.Display.Bounds.Width,
                height = w.Display.Bounds.Height,
                spaceId = w.Space.Id,
            }),
            assets = data.MediaAssets.Values.ToDictionary(a => a.Id, a => new
            {
                a.Name,
                a.Kind,
                a.Path,
                missing = a.Kind == "folder" ? !Directory.Exists(a.Path) : !File.Exists(a.Path),
            }),
            settings = new
            {
                startWithWindows = Autostart.IsEnabled(app.Options),
                data.Settings.PauseOnCover,
                data.Settings.PauseWhenUnfocused,
                data.Settings.Saver,
                saverActive = app.SaverActive,
                data.Settings.Gpu,
                gpuInUse = app.GpuInUse,
                gpuChoice = GpuAdapters.List().Count > 1,
                hasBattery = ProstirApp.HasBattery,
                data.Settings.Language,
                desktopsFolder = app.Store.DesktopsBase,
                defaultDesktopsFolder = app.Store.DefaultDesktopsBase,
                dataFolder = app.Store.Root,
                isDefaultDesktops = string.IsNullOrWhiteSpace(data.Settings.DesktopsFolder),
                windowsDesktopItems = app.WindowsDesktopItems().Count,
                data.Settings.WinTabOverview,
                winTabActive = app.WinTabActive,
                data.Settings.CheckUpdates,
            },
            update = new
            {
                state = app.Updates.State,
                message = app.Updates.Message,
                progress = app.Updates.Progress,
                current = Updater.Current.ToString(3),
                latest = app.Updates.Latest?.Version.ToString(),
                notes = app.Updates.Latest?.Notes,
                size = app.Updates.Latest?.Size,
                checkedAt = (app.Updates.LastCheck ?? data.Settings.LastUpdateCheck)?.ToString("yyyy-MM-dd HH:mm"),
            },
            version = Application.ProductVersion.Split('+')[0],
            safe = app.Options.Safe,
        });
    }

    private void SendSelect() => Send(new { type = "select", space = pendingSelect.space, page = pendingSelect.page });

    private void Send(object message)
    {
        if (!ready || IsDisposed || web.CoreWebView2 == null) return;
        try { web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, StateStore.Json)); }
        catch (Exception ex) { Log.Error("PostWebMessage", ex); }
    }

    private void Toast(string text, bool error = false) => Send(new { type = "toast", message = text, error });

    // ---- messages ----------------------------------------------------------------------------

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement msg;
        try { msg = JsonDocument.Parse(e.WebMessageAsJson).RootElement; }
        catch { return; }
        string type = msg.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
        string Str(string name) => msg.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        Space? Space() => app.Store.Find(Str("id"));

        try
        {
            switch (type)
            {
                case "ready":
                    ready = true;
                    SendState();
                    SendSelect();
                    break;
                case "space" when Space() is { } space && msg.TryGetProperty("patch", out var patch):
                    switch (Str("section"))
                    {
                        case "background":
                            space.Background = Valid(Merge(space.Background, patch));
                            BackgroundChoices.Record(app.Store.Data, space);
                            break;
                        case "appearance": space.Appearance = Valid(Merge(space.Appearance, patch)); break;
                        case "icons": space.Icons = Valid(Merge(space.Icons, patch)); break;
                        default: return;
                    }
                    app.Store.Touch();
                    app.Refresh(space);
                    break;
                case "spaceName" when Space() is { } space:
                    app.RenameSpace(space, Str("name"));
                    break;
                case "createSpace":
                    var created = app.CreateSpace(Str("name"));
                    Send(new { type = "select", space = created.Id, page = "background" });
                    break;
                case "archiveSpace" when Space() is { } space:
                    app.ArchiveSpace(space);
                    break;
                case "restoreSpace":
                    app.RestoreSpace(Str("id"));
                    break;
                case "moveSpace" when Space() is { } space:
                    app.MoveSpace(space, msg.GetProperty("delta").GetInt32());
                    break;
                case "assign" when Space() is { } space:
                    app.Assign(Str("display"), space);
                    break;
                case "devInstallScene" when Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1":
                    try { Send(new { type = "devResult", key = app.Scenes.Install(Str("path")) }); }
                    catch (Exception ex) { Send(new { type = "devResult", error = ex.Message }); }
                    app.RefreshAll();
                    break;
                case "openSceneFolder":
                    app.Scenes.EnsureUserFolder();
                    Prostir.Shell.ShellOps.Open(app.Scenes.UserRoot, Handle);
                    break;
                case "removeScene" when app.Scenes.Find(Str("key")) is { Builtin: false } scene:
                    if (MessageBox.Show(this, string.Format(app.Text("removeSceneAsk"), SceneName(scene)), "Prostir+",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) break;
                    if (!Prostir.Shell.ShellOps.Delete([scene.Dir], permanent: false, Handle)) break;
                    app.Scenes.Reload();
                    foreach (var s in app.Store.Data.Spaces.Where(s => s.Background.Scene == scene.Key))
                        s.Background.Scene = app.Scenes.DefaultKey;
                    app.Store.Touch();
                    app.RefreshAll();
                    break;
                case "pickMedia" when Space() is { } space:
                    PickMedia(space, Str("kind"));
                    break;
                case "bgGroup" when Space() is { } space && BackgroundChoices.Groups.Contains(Str("group")):
                    // Another kind of background: this one is remembered, that one comes back as it was.
                    bool needsFile = BackgroundChoices.SwitchGroup(space, Str("group"));
                    space.Background = Valid(space.Background);
                    BackgroundChoices.Record(app.Store.Data, space);
                    app.Store.Touch();
                    app.Refresh(space);
                    if (needsFile) PickMedia(space, Str("group") == "video" ? "video" : "images");
                    break;
                case "applyRecent" when Space() is { } space && msg.TryGetProperty("index", out var recentIndex):
                    if (BackgroundChoices.ApplyRecent(app.Store.Data, space, Str("group"), recentIndex.GetInt32()))
                    {
                        space.Background = Valid(space.Background);
                        BackgroundChoices.Record(app.Store.Data, space);
                        app.Store.Touch();
                        app.Refresh(space);
                    }
                    break;
                case "removeRecent" when msg.TryGetProperty("index", out var removeIndex):
                    if (BackgroundChoices.RemoveRecent(app.Store.Data, Str("group"), removeIndex.GetInt32()))
                    {
                        app.Store.Touch();
                        SendState();
                    }
                    break;
                case "openFolder":
                    string path = Str("target") switch
                    {
                        "desktops" => app.Store.DesktopsBase,
                        "data" => app.Store.Root,
                        _ => app.Store.Find(Str("target")) is { } s ? app.Store.Folder(s) : "",
                    };
                    if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
                    break;
                case "checkUpdate": app.CheckUpdatesNow(); break;
                case "downloadUpdate": _ = app.Updates.DownloadAsync(); break;
                case "cancelUpdate": app.Updates.CancelDownload(); break;
                case "installUpdate": app.Updates.Install(); break;
                case "openReleases":
                    Process.Start(new ProcessStartInfo(app.Updates.Latest?.Page ?? Updater.ReleasesPage) { UseShellExecute = true });
                    break;
                case "setting":
                    ChangeSetting(Str("key"), msg.GetProperty("value"));
                    break;
                case "windowsDesktop":
                    if (app.Store.Find(Str("id")) is { } moveSpace)
                    {
                        // "confirmed" is honoured only with PROSTIR_DEVTOOLS=1 (tests cannot click the question)
                        string? result = app.MoveWindowsDesktop(moveSpace, Str("direction") == "in", this, ask: Str("confirmed") != "yes");
                        if (result != null) Toast(result);
                        SendState();
                    }
                    break;
                case "chooseDesktopsFolder":
                    ChooseDesktopsFolder();
                    break;
                case "resetDesktopsFolder":
                    MoveDesktopsTo(app.Store.DefaultDesktopsBase);
                    break;
                case "devMoveDesktops" when Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1":
                    MoveDesktopsTo(Str("path")); // test hook: the folder picker without the dialog
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Settings message {type}", ex);
            Toast(ex.Message, error: true);
        }
    }

    /// <summary>Applies the page's changes to a settings object; unknown keys are ignored.</summary>
    private static T Merge<T>(T current, JsonElement patch) where T : class
    {
        var node = JsonSerializer.SerializeToNode(current, StateStore.Json)!.AsObject();
        foreach (var p in patch.EnumerateObject())
            if (node.ContainsKey(p.Name)) node[p.Name] = JsonNode.Parse(p.Value.GetRawText());
        return node.Deserialize<T>(StateStore.Json) ?? current;
    }

    private string SceneName(SceneInfo scene)
    {
        var name = scene.Manifest["name"];
        if (name is System.Text.Json.Nodes.JsonObject names)
            return names[app.Store.Data.Settings.Language]?.ToString() ?? names["en"]?.ToString() ?? scene.Folder;
        return name?.ToString() ?? scene.Folder;
    }

    private static BackgroundSettings Valid(BackgroundSettings b)
    {
        string[] types = ["solid", "gradient", "image", "video", "slideshow", "scene"];
        if (!types.Contains(b.Type)) b.Type = "gradient";
        if (b.GradientType is not ("linear" or "radial")) b.GradientType = "linear";
        if (b.Fit is not ("fill" or "fit" or "stretch" or "center" or "tile")) b.Fit = "fill";
        b.Dim = Math.Clamp(b.Dim, 0, 0.9);
        b.Blur = Math.Clamp(b.Blur, 0, 60);
        b.Brightness = Math.Clamp(b.Brightness, 0.2, 2);
        b.Volume = Math.Clamp(b.Volume, 0, 1);
        b.Speed = Math.Clamp(b.Speed, 0.25, 4);
        b.IntervalSeconds = Math.Clamp(b.IntervalSeconds, 3, 86400);
        b.CrossfadeMs = Math.Clamp(b.CrossfadeMs, 0, 5000);
        b.Stops ??= new();
        b.Assets ??= new();
        b.RenderScale = Math.Clamp(b.RenderScale, 0.35, 1);
        if (string.IsNullOrEmpty(b.Scene) || !(b.Scene.StartsWith("builtin:") || b.Scene.StartsWith("pkg:") || b.Scene.StartsWith("asset:"))) b.Scene = "builtin:waves";
        b.Scene = SceneLibrary.Canonical(b.Scene);
        b.SceneParams ??= new();
        return b;
    }

    private static AppearanceSettings Valid(AppearanceSettings a)
    {
        if (a.Labels is not ("always" or "hover" or "never")) a.Labels = "always";
        a.FontSize = Math.Clamp(a.FontSize, 9, 20);
        a.Lines = Math.Clamp(a.Lines, 1, 3);
        return a;
    }

    private static IconLayout Valid(IconLayout i)
    {
        if (i.Mode is not ("free" or "grid" or "auto")) i.Mode = "grid";
        if (i.Sort is not ("name" or "size" or "type" or "modified")) i.Sort = "name";
        i.Size = Math.Clamp(i.Size, 24, 128);
        i.Spacing = Math.Clamp(i.Spacing, 0, 48);
        return i;
    }

    private void ChangeSetting(string key, JsonElement value)
    {
        var s = app.Store.Data.Settings;
        switch (key)
        {
            case "startWithWindows": app.SetStartWithWindows(value.GetBoolean()); break;
            case "pauseOnCover": s.PauseOnCover = value.GetBoolean(); break;
            case "checkUpdates": s.CheckUpdates = value.GetBoolean(); break;
            case "pauseWhenUnfocused": s.PauseWhenUnfocused = value.GetBoolean(); break;
            case "gpu" when value.GetString() is "integrated" or "auto":
                s.Gpu = value.GetString()!;
                break;
            case "saver" when value.GetString() is "battery" or "always" or "off":
                s.Saver = value.GetString()!;
                app.UpdateSaver();
                break;
            case "winTabOverview":
                s.WinTabOverview = value.GetBoolean();
                app.ApplyWinTab();
                break;
            case "language" when value.GetString() is "uk" or "en":
                s.Language = value.GetString()!;
                Text = app.Text("settingsTitle");
                break;
            default: return;
        }
        app.Store.Touch();
        app.RefreshAll();
    }

    // ---- pickers -----------------------------------------------------------------------------

    /// <summary>The folder a picker of this kind opened last, or the usual Windows folder.</summary>
    private string StartFolder(string kind, Environment.SpecialFolder fallback)
    {
        var folders = app.Store.Data.Settings.LastFolders;
        return folders.TryGetValue(kind, out var last) && Directory.Exists(last) ? last : Environment.GetFolderPath(fallback);
    }

    private void RememberFolder(string kind, string path)
    {
        string? folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) app.Store.Data.Settings.LastFolders[kind] = folder;
    }

    /// <summary>
    /// Pictures (one → a picture, several or a folder → a slideshow), a video, or a scene file.
    /// Each picker starts in the folder it was last used in.
    /// </summary>
    private void PickMedia(Space space, string kind)
    {
        var data = app.Store.Data;
        string Filter(string label, string[] exts) => $"{label}|{string.Join(";", exts.Select(x => "*" + x))}";
        List<string> paths = new();
        string type;
        if (kind == "folder")
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = app.Text("chooseFolder"), UseDescriptionForTitle = true,
                InitialDirectory = StartFolder("image", Environment.SpecialFolder.MyPictures),
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            paths.Add(dialog.SelectedPath);
            RememberFolder("image", Path.GetDirectoryName(dialog.SelectedPath.TrimEnd('\\')) ?? dialog.SelectedPath);
            type = "slideshow";
        }
        else if (kind == "scene")
        {
            using var dialog = new OpenFileDialog
            {
                Title = app.Text("chooseScene"),
                Filter = $"{app.Text("sceneFiles")}|*.zip;scene.json;{string.Join(";", MediaLibrary.SceneExtensions.Select(x => "*" + x))}",
                InitialDirectory = StartFolder("scene", Environment.SpecialFolder.MyDocuments),
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            RememberFolder("scene", dialog.FileName);
            string key;
            if (MediaLibrary.SceneExtensions.Contains(Path.GetExtension(dialog.FileName).ToLowerInvariant()))
                key = "asset:" + MediaLibrary.Add(data, dialog.FileName).Id; // a bare shader: used where it is, edits show at once
            else
            {
                try { key = app.Scenes.Install(dialog.FileName); }
                catch (Exception ex)
                {
                    Log.Info($"Scene not added ({dialog.FileName}): {ex.Message}");
                    MessageBox.Show(this, app.Text("sceneNotAdded") + "\n\n" + ex.Message, "Prostir+", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            space.Background.Type = "scene";
            space.Background.Scene = key;
            BackgroundChoices.Record(data, space);
            app.Store.Touch();
            app.Refresh(space);
            return;
        }
        else
        {
            bool video = kind == "video";
            using var dialog = new OpenFileDialog
            {
                Title = app.Text(video ? "chooseVideo" : "chooseImages"),
                Filter = video ? Filter(app.Text("videos"), MediaLibrary.VideoExtensions) : Filter(app.Text("images"), MediaLibrary.ImageExtensions),
                Multiselect = !video,
                InitialDirectory = StartFolder(video ? "video" : "image", video ? Environment.SpecialFolder.MyVideos : Environment.SpecialFolder.MyPictures),
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            paths.AddRange(dialog.FileNames);
            RememberFolder(video ? "video" : "image", dialog.FileNames[0]);
            type = video ? "video" : paths.Count > 1 ? "slideshow" : "image";
        }
        space.Background.Type = type;
        space.Background.Assets = paths.Select(p => MediaLibrary.Add(data, p).Id).ToList();
        BackgroundChoices.Record(data, space);
        app.Store.Touch();
        app.Refresh(space);
    }

    private void ChooseDesktopsFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = app.Text("chooseDesktopsFolder"),
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            InitialDirectory = app.Store.DesktopsBase,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        MoveDesktopsTo(dialog.SelectedPath);
    }

    private void MoveDesktopsTo(string folder)
    {
        Send(new { type = "busy", busy = true });
        string? error;
        try { error = app.MoveDesktops(folder, Handle); }
        finally { Send(new { type = "busy", busy = false }); }
        if (error != null) Toast(error, error: true);
        else Send(new { type = "moved" });
        SendState();
    }
}
