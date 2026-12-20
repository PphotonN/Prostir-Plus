using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prostir.Core;

// Persistent configuration, schema 4.
// Every class keeps unknown JSON properties in Extra, so data written by older or newer
// versions (media library, style presets, legacy scenes, ...) survives a load/save round trip.

public sealed class AppState
{
    public const int CurrentSchema = 4;

    public int SchemaVersion { get; set; }
    public List<Space> Spaces { get; set; } = new();
    public List<Space> ArchivedSpaces { get; set; } = new();

    /// <summary>Stable display id → id of the space shown on that display.</summary>
    public Dictionary<string, string> Assignments { get; set; } = new();

    public AppSettings Settings { get; set; } = new();

    /// <summary>Pictures, videos and folders used as backgrounds, by id. Files stay where the user keeps them.</summary>
    public Dictionary<string, MediaAsset> MediaAssets { get; set; } = new();

    /// <summary>Recently used backgrounds per kind (color | image | video | scene), newest first: quick picks in Settings.</summary>
    public Dictionary<string, List<JsonElement>> RecentBackgrounds { get; set; } = new();

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class MediaAsset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>image | video | folder | scene (a GLSL shader file)</summary>
    public string Kind { get; set; } = "image";
    public bool Imported { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class AppSettings
{
    public bool StartWithWindows { get; set; }
    /// <summary>The folder each picker opened last (image | video | scene), so the next one starts there.</summary>
    public Dictionary<string, string> LastFolders { get; set; } = new();
    /// <summary>Win+Tab opens the Prostir+ overview instead of Windows Task View.</summary>
    public bool WinTabOverview { get; set; } = true;
    /// <summary>Look for a newer release on GitHub once a day (installing always waits for the user).</summary>
    public bool CheckUpdates { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>The newest version the tray already told about, so it says so once.</summary>
    public string? NotifiedVersion { get; set; }
    public bool PauseOnCover { get; set; } = true;
    /// <summary>Video backgrounds slow to a stop while an app on that display has the focus, and come back on the desktop.</summary>
    public bool PauseWhenUnfocused { get; set; } = true;
    /// <summary>Power saver: "battery" (only while a laptop runs on battery), "always" or "off".</summary>
    public string Saver { get; set; } = "battery";
    /// <summary>Graphics: "integrated" (the power-saving adapter when there are two) or "auto" (Windows decides).</summary>
    public string Gpu { get; set; } = "integrated";
    /// <summary>system | light | dark</summary>
    public string ManagerTheme { get; set; } = "system";
    /// <summary>uk | en</summary>
    public string Language { get; set; } = "uk";
    /// <summary>
    /// Folder that holds the spaces' desktop folders (&lt;folder&gt;\&lt;space id&gt;\Desktop), for keeping
    /// them off the system drive. Null: the data folder's "Prostir+" subfolder.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DesktopsFolder { get; set; }
    /// <summary>
    /// The look new zones, bars and widgets get, by kind (zone | bar | widget). Filled once from the
    /// containers already on the desktops; changed by "Make default" and "Apply to all".
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, ContainerStyle>? DefaultStyles { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class Space
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Простір";
    public IconLayout Icons { get; set; } = new();

    /// <summary>
    /// Manual icon positions keyed by file name. X and Y are fractions (0..1) of the free
    /// area (display work area minus one icon cell), so layouts survive resolution changes.
    /// </summary>
    public Dictionary<string, Position> Positions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<Container> Containers { get; set; } = new();
    public BackgroundSettings Background { get; set; } = new();
    public AppearanceSettings Appearance { get; set; } = new();

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class Position
{
    public double X { get; set; }
    public double Y { get; set; }
    /// <summary>Edge the icon keeps its distance to when the screen size changes: l | c | r (and t | c | b as l | c | r).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Ax { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Dx { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Ay { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Dy { get; set; }
}

public sealed class IconLayout
{
    /// <summary>free | grid | auto</summary>
    public string Mode { get; set; } = "grid";
    /// <summary>name | size | type | modified</summary>
    public string Sort { get; set; } = "name";
    public bool Descending { get; set; }
    public bool FoldersFirst { get; set; } = true;
    public int Size { get; set; } = 48;
    public int Spacing { get; set; } = 8;
    public bool Show { get; set; } = true;
    public bool ShowContainers { get; set; } = true;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A zone, a bar or a widget. Bounds are fractions (0..1) of the display work area.</summary>
public sealed class Container
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>zone | bar | widget</summary>
    public string Kind { get; set; } = "zone";
    /// <summary>Widgets only: clock | calendar | system | notes | timer | media.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Widget { get; set; }
    /// <summary>Widgets only: the widget's own settings (see ui/js/widgets.js), and a note's text.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, JsonElement>? Options { get; set; }
    public string Name { get; set; } = "Зона";
    public double X { get; set; } = .1;
    public double Y { get; set; } = .1;
    public double Width { get; set; } = .3;
    public double Height { get; set; } = .3;
    public string Orientation { get; set; } = "horizontal";
    public bool Collapsed { get; set; }
    public bool Locked { get; set; }
    public bool ShowTitle { get; set; } = true;
    /// <summary>Show the header strip (title, collapse button). Without it the zone is just its icons.</summary>
    public bool ShowHeader { get; set; } = true;

    /// <summary>Zones only: a tab on this screen edge (left | right | top | bottom) instead of a zone on the
    /// desktop; clicking the tab slides the zone out. Null = an ordinary zone (its place is kept for then).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Dock { get; set; }
    /// <summary>Where the tab starts along its edge, 0..1.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? DockAt { get; set; }

    // Anchored placement in CSS px (see layout.js): survives resolution and window size changes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Ax { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Dx { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Ay { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Dy { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Pw { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Ph { get; set; }

    public ContainerStyle Style { get; set; } = new();

    /// <summary>How a zone lays out its files: grid | shelves (rows split by shelf lines) | list | free (any cell of a grid).</summary>
    public string Arrange { get; set; } = "grid";
    /// <summary>Free arrangement: cell [column, row] of each file inside the zone.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, int[]>? Cells { get; set; }

    /// <summary>Member file names in display order; "|id" entries are separators (bars) or shelf lines (zones).
    /// A file belongs to at most one container.</summary>
    public List<string> Items { get; set; } = new();

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>Look of one zone or bar.</summary>
public sealed class ContainerStyle
{
    /// <summary>Background colour (#rrggbb).</summary>
    public string Color { get; set; } = "#22242c";
    /// <summary>Background opacity 0..1 (0 = only the icons).</summary>
    public double Opacity { get; set; } = 0.62;
    /// <summary>Blur of what is behind, px (acrylic).</summary>
    public double Blur { get; set; } = 30;
    public bool Border { get; set; } = true;
    /// <summary>Title and count colour (#rrggbb).</summary>
    public string TitleColor { get; set; } = "#ffffff";
    /// <summary>Tint of a docked zone's tab (#rrggbb); null = the zone's own colour.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TabColor { get; set; }
    /// <summary>Size of a docked zone's tab, 1 = normal; null = normal.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? TabScale { get; set; }

    public ContainerStyle Copy() => new()
    {
        Color = Color, Opacity = Opacity, Blur = Blur, Border = Border, TitleColor = TitleColor, TabColor = TabColor, TabScale = TabScale,
    };

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class BackgroundSettings
{
    /// <summary>solid | gradient | image | video | slideshow | scene</summary>
    public string Type { get; set; } = "gradient";
    public string Color { get; set; } = "#1b2a4a";
    /// <summary>linear | radial</summary>
    public string GradientType { get; set; } = "linear";
    public double Angle { get; set; } = 135;
    public List<GradientStop> Stops { get; set; } = new()
    {
        new() { Color = "#203a6b", Position = 0 },
        new() { Color = "#0d1428", Position = 1 },
    };
    public double Dim { get; set; }

    /// <summary>Media asset ids: one image or video, or several images / a folder for a slideshow.</summary>
    public List<string> Assets { get; set; } = new();
    /// <summary>fill | fit | stretch | center | tile</summary>
    public string Fit { get; set; } = "fill";
    public double AlignX { get; set; } = 50;
    public double AlignY { get; set; } = 50;
    public double Blur { get; set; }
    public double Brightness { get; set; } = 1;
    public bool Muted { get; set; } = true;
    public double Volume { get; set; } = 0.5;
    public double Speed { get; set; } = 1;
    public int IntervalSeconds { get; set; } = 30;
    public bool Shuffle { get; set; }
    public int CrossfadeMs { get; set; } = 800;
    public bool PauseOnBattery { get; set; }

    /// <summary>For type "scene": "builtin:&lt;folder&gt;" (shipped), "pkg:&lt;folder&gt;" (added by the user) or "asset:&lt;media asset id&gt;" (a shader file).</summary>
    public string Scene { get; set; } = "builtin:waves";
    /// <summary>The scene follows the mouse (off unless turned on).</summary>
    public bool Interactive { get; set; }
    /// <summary>Scene resolution relative to the screen (lower = lighter).</summary>
    public double RenderScale { get; set; } = 0.75;
    /// <summary>Each scene's own settings (its scene.json "params") as changed here: scene key → setting id → value.</summary>
    public Dictionary<string, Dictionary<string, JsonElement>> SceneParams { get; set; } = new();

    /// <summary>The last settings of each kind (color | image | video | scene) in this space, so switching kinds and back restores them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, JsonElement>? Remembered { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class GradientStop
{
    public string Color { get; set; } = "#000000";
    public double Position { get; set; }
}

public sealed class AppearanceSettings
{
    public string Accent { get; set; } = "#60a5fa";
    public string TextColor { get; set; } = "#ffffff";
    public bool TextShadow { get; set; } = true;
    /// <summary>always | hover | never</summary>
    public string Labels { get; set; } = "always";
    public int FontSize { get; set; } = 12;
    public int Lines { get; set; } = 2;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
