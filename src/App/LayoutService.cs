using System.Text.Json;
using Prostir.Core;

namespace Prostir.App;

/// <summary>
/// Changes to how items are arranged: positions, container membership, icon options. Each call is
/// one logical transaction on the state (saved shortly after) and refreshes the affected display.
/// Files on disk are never touched here.
/// </summary>
internal sealed class LayoutService(ProstirApp app)
{
    private StateStore Store => app.Store;

    public void ItemRenamed(Space space, string oldName, string newName)
    {
        if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) || oldName == newName) return;
        bool changed = false;
        if (space.Positions.Remove(oldName, out var pos)) { space.Positions[newName] = pos; changed = true; }
        foreach (var c in space.Containers)
        {
            int i = c.Items.FindIndex(n => string.Equals(n, oldName, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) { c.Items[i] = newName; changed = true; }
        }
        if (changed) Commit(space);
    }

    /// <summary>Places items on the desktop itself; items dragged out of a zone or bar leave it.</summary>
    public void SetPositions(Space space, JsonElement positions)
    {
        var hadFiles = BarsWithFiles(space);
        foreach (var p in positions.EnumerateArray())
        {
            string? name = p.GetProperty("name").GetString();
            if (string.IsNullOrEmpty(name)) continue;
            foreach (var c in space.Containers)
            {
                c.Items.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                c.Cells?.Remove(name);
            }
            space.Positions[name] = new Position
            {
                X = Math.Clamp(p.GetProperty("x").GetDouble(), 0, 1),
                Y = Math.Clamp(p.GetProperty("y").GetDouble(), 0, 1),
                Ax = Anchor(p, "ax"),
                Dx = Offset(p, "dx"),
                Ay = Anchor(p, "ay"),
                Dy = Offset(p, "dy"),
            };
        }
        DropEmptiedBars(space, hadFiles);
        Commit(space);
    }

    /// <summary>Moves items into a container at an index, or back to the desktop when containerId is null.</summary>
    public void MoveToContainer(Space space, IEnumerable<string> names, string? containerId, int index, int[]? cell = null)
    {
        var list = names.ToList();
        var hadFiles = BarsWithFiles(space);
        foreach (var c in space.Containers)
        {
            c.Items.RemoveAll(n => list.Contains(n, StringComparer.OrdinalIgnoreCase));
            if (c.Cells != null) foreach (var n in list) c.Cells.Remove(n);
        }
        var target = containerId == null ? null : space.Containers.FirstOrDefault(c => c.Id == containerId && c.Kind != "widget");
        if (target != null)
        {
            index = index < 0 || index > target.Items.Count ? target.Items.Count : index;
            target.Items.InsertRange(index, list);
            if (cell is { Length: 2 } && target.Arrange == "free")
            {
                target.Cells ??= new(StringComparer.OrdinalIgnoreCase);
                // Several files dropped together go to the cells after the first, in reading order.
                for (int i = 0; i < list.Count; i++) if (!IsSeparator(list[i])) target.Cells[list[i]] = [cell[0] + i, cell[1]];
            }
        }
        DropEmptiedBars(space, hadFiles);
        Commit(space);
    }

    public static bool IsSeparator(string name) => name.StartsWith('|');

    private static HashSet<string> BarsWithFiles(Space space) =>
        space.Containers.Where(c => c.Kind == "bar" && c.Items.Any(n => !IsSeparator(n))).Select(c => c.Id).ToHashSet();

    /// <summary>A bar whose last file was taken out is removed (a new, still empty bar stays).</summary>
    private static void DropEmptiedBars(Space space, HashSet<string> hadFiles) =>
        space.Containers.RemoveAll(c => c.Kind == "bar" && hadFiles.Contains(c.Id) && !c.Items.Any(n => !IsSeparator(n)));

    /// <summary>Files that left the space folder (moved to another space, deleted) leave their containers too.</summary>
    public void Forget(Space space, IEnumerable<string> names)
    {
        var list = names.ToList();
        var hadFiles = BarsWithFiles(space);
        foreach (var c in space.Containers)
        {
            c.Items.RemoveAll(n => list.Contains(n, StringComparer.OrdinalIgnoreCase));
            if (c.Cells != null) foreach (var n in list) c.Cells.Remove(n);
        }
        foreach (var n in list) space.Positions.Remove(n);
        DropEmptiedBars(space, hadFiles);
        Commit(space);
    }

    /// <summary>Free zone arrangement: the cells of files moved inside the zone.</summary>
    public void SetCells(Space space, string id, JsonElement cells)
    {
        var c = space.Containers.FirstOrDefault(x => x.Id == id);
        if (c == null) return;
        c.Cells ??= new(StringComparer.OrdinalIgnoreCase);
        foreach (var p in cells.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 2)
                c.Cells[p.Name] = [Math.Clamp(p.Value[0].GetInt32(), 0, 200), Math.Clamp(p.Value[1].GetInt32(), 0, 200)];
        Commit(space);
    }


    // ---- zones and bars ------------------------------------------------------------------

    /// <summary>Creates a zone or bar at a point (fractions of the work area), optionally with items.</summary>
    public Container CreateContainer(Space space, string kind, double x, double y, IEnumerable<string>? names = null)
    {
        var c = new Container
        {
            Kind = kind == "bar" ? "bar" : "zone",
            Name = NextContainerName(space, kind),
            X = Math.Clamp(x, 0, 0.95),
            Y = Math.Clamp(y, 0, 0.95),
            Width = kind == "bar" ? 0 : 0.24,
            Height = kind == "bar" ? 0 : 0.30,
            Style = DefaultStyle(kind == "bar" ? "bar" : "zone"),
        };
        space.Containers.Add(c);
        if (names != null) MoveToContainer(space, names, c.Id, -1);
        else Commit(space);
        return c;
    }

    /// <summary>Widget types and their size when added, in CSS px.</summary>
    public static readonly IReadOnlyDictionary<string, (int W, int H)> WidgetSizes = new Dictionary<string, (int, int)>
    {
        ["clock"] = (280, 140), ["calendar"] = (292, 288), ["system"] = (300, 236),
        ["notes"] = (272, 232), ["timer"] = (260, 176), ["media"] = (340, 132),
    };

    /// <summary>Adds a widget with its top-left corner at a point (fractions of the work area).</summary>
    public Container CreateWidget(Space space, string type, double x, double y, Size area)
    {
        if (!WidgetSizes.TryGetValue(type, out var size)) type = "clock";
        size = WidgetSizes[type];
        double w = area.Width > 0 ? (double)size.W / area.Width : .2, h = area.Height > 0 ? (double)size.H / area.Height : .2;
        var c = new Container
        {
            Kind = "widget",
            Widget = type,
            Name = app.Text("widget_" + type),
            X = Math.Clamp(x, 0, Math.Max(0, 1 - w)),
            Y = Math.Clamp(y, 0, Math.Max(0, 1 - h)),
            Width = w,
            Height = h,
            Pw = size.W,
            Ph = size.H,
            ShowHeader = false,
            Options = new(),
            Style = DefaultStyle("widget"),
        };
        space.Containers.Add(c);
        Commit(space);
        return c;
    }

    /// <summary>
    /// Widget settings from the page: plain values only, short keys; a note's text up to 20 000
    /// characters. Null removes a setting.
    /// </summary>
    public void SetWidgetOptions(Space space, JsonElement msg, Prostir.Desktop.DesktopWindow? from)
    {
        var c = space.Containers.FirstOrDefault(x => x.Id == msg.GetProperty("id").GetString() && x.Kind == "widget");
        if (c == null || !msg.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Object) return;
        c.Options ??= new();
        foreach (var p in options.EnumerateObject())
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(p.Name, "^[A-Za-z][A-Za-z0-9]{0,31}$")) continue;
            var v = p.Value;
            bool ok = v.ValueKind switch
            {
                JsonValueKind.String => v.GetString()!.Length <= (p.Name == "text" ? 20000 : 200),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => true,
                JsonValueKind.Null => true,
                JsonValueKind.Array => v.GetArrayLength() <= 16 && v.EnumerateArray().All(e => e.ValueKind is JsonValueKind.String or JsonValueKind.Number),
                _ => false,
            };
            if (!ok) continue;
            if (v.ValueKind == JsonValueKind.Null) c.Options.Remove(p.Name);
            else if (c.Options.Count < 40 || c.Options.ContainsKey(p.Name)) c.Options[p.Name] = v.Clone();
        }
        // The page that sent it already shows it (and may be typing): only the others redraw.
        Store.Touch();
        app.Refresh(space, except: from);
    }

    private string NextContainerName(Space space, string kind)
    {
        string baseName = app.Text(kind == "bar" ? "barName" : "zoneName");
        for (int i = 1; ; i++)
        {
            string name = i == 1 ? baseName : $"{baseName} {i}";
            if (!space.Containers.Any(c => string.Equals(c.Name, name, StringComparison.CurrentCultureIgnoreCase))) return name;
        }
    }

    public void SetContainerBounds(Space space, JsonElement msg)
    {
        var c = space.Containers.FirstOrDefault(x => x.Id == msg.GetProperty("id").GetString());
        if (c == null) return; // the page refuses to move locked ones; anchoring them once is fine
        c.X = Math.Clamp(msg.GetProperty("x").GetDouble(), 0, 1);
        c.Y = Math.Clamp(msg.GetProperty("y").GetDouble(), 0, 1);
        if (msg.TryGetProperty("w", out var w)) c.Width = Math.Clamp(w.GetDouble(), 0.02, 1);
        if (msg.TryGetProperty("h", out var h)) c.Height = Math.Clamp(h.GetDouble(), 0.02, 1);
        c.Ax = Anchor(msg, "ax") ?? c.Ax;
        c.Dx = Offset(msg, "dx") ?? c.Dx;
        c.Ay = Anchor(msg, "ay") ?? c.Ay;
        c.Dy = Offset(msg, "dy") ?? c.Dy;
        if (msg.TryGetProperty("pw", out var pw)) c.Pw = Math.Clamp(pw.GetDouble(), 40, 16384);
        if (msg.TryGetProperty("ph", out var ph)) c.Ph = Math.Clamp(ph.GetDouble(), 30, 16384);
        Commit(space);
    }

    public static readonly string[] DockEdges = ["left", "right", "top", "bottom"];

    /// <summary>Makes a zone a tab on a screen edge (dock = edge), or an ordinary zone again (dock = null).</summary>
    public void SetContainerDock(Space space, JsonElement msg)
    {
        var c = space.Containers.FirstOrDefault(x => x.Id == msg.GetProperty("id").GetString());
        if (c == null || !(c.Kind == "zone" || c is { Kind: "widget", Widget: "system" })) return; // zones, and the system monitor
        string? dock = msg.TryGetProperty("dock", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        if (dock != null && !DockEdges.Contains(dock)) return;
        c.Dock = dock;
        if (dock != null)
        {
            c.DockAt = msg.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Number ? Math.Clamp(at.GetDouble(), 0, 1) : c.DockAt ?? 0.4;
        }
        Commit(space);
    }

    /// <summary>Look of a zone or bar; only the given properties change.</summary>
    public void SetContainerStyle(Space space, JsonElement msg)
    {
        var c = space.Containers.FirstOrDefault(x => x.Id == msg.GetProperty("id").GetString());
        if (c == null) return;
        var s = c.Style;
        if (msg.TryGetProperty("color", out var color) && IsColor(color.GetString())) s.Color = color.GetString()!;
        if (msg.TryGetProperty("titleColor", out var tc) && IsColor(tc.GetString())) s.TitleColor = tc.GetString()!;
        if (msg.TryGetProperty("opacity", out var o)) s.Opacity = Math.Clamp(o.GetDouble(), 0, 1);
        if (msg.TryGetProperty("blur", out var b)) s.Blur = Math.Clamp(b.GetDouble(), 0, 60);
        if (msg.TryGetProperty("border", out var border)) s.Border = border.GetBoolean();
        if (msg.TryGetProperty("tabColor", out var tab))
            s.TabColor = tab.ValueKind == JsonValueKind.String && IsColor(tab.GetString()) ? tab.GetString() : null;
        if (msg.TryGetProperty("tabScale", out var ts) && ts.ValueKind == JsonValueKind.Number)
        {
            var scale = Math.Clamp(ts.GetDouble(), 0.7, 2);
            s.TabScale = Math.Abs(scale - 1) < 0.001 ? null : scale;
        }
        if (msg.TryGetProperty("showHeader", out var sh)) c.ShowHeader = sh.GetBoolean();
        if (msg.TryGetProperty("showTitle", out var st)) c.ShowTitle = st.GetBoolean();
        Commit(space);
    }

    public ContainerStyle DefaultStyle(string kind) =>
        app.Store.Data.Settings.DefaultStyles?.GetValueOrDefault(kind)?.Copy() ?? new ContainerStyle();

    /// <summary>
    /// "default": this container's look becomes the look of new ones of its kind.
    /// "all": every zone, bar and widget on every space gets it, and it is the default for all kinds.
    /// </summary>
    public void ShareStyle(Space space, string id, string scope)
    {
        var c = space.Containers.FirstOrDefault(x => x.Id == id);
        if (c == null) return;
        var defaults = app.Store.Data.Settings.DefaultStyles ??= new();
        if (scope == "all")
        {
            foreach (var other in app.Store.Data.Spaces.SelectMany(s => s.Containers))
                if (other != c) other.Style = c.Style.Copy();
            foreach (var kind in new[] { "zone", "bar", "widget" }) defaults[kind] = c.Style.Copy();
        }
        else defaults[c.Kind] = c.Style.Copy();
        app.Store.Touch();
        app.RefreshAll();
    }

    private static bool IsColor(string? value) =>
        value != null && System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$");

    private static string? Anchor(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.GetString() is "l" or "c" or "r" ? v.GetString() : null;

    private static double? Offset(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? Math.Clamp(v.GetDouble(), -16384, 16384) : null;

    public void UpdateContainer(Space space, string id, Action<Container> change)
    {
        var c = space.Containers.FirstOrDefault(x => x.Id == id);
        if (c == null) return;
        change(c);
        Commit(space);
    }

    /// <summary>Deletes a zone or bar; its files stay and return to the desktop.</summary>
    public List<string> DeleteContainer(Space space, string id)
    {
        var c = space.Containers.FirstOrDefault(x => x.Id == id);
        if (c == null) return new();
        space.Containers.Remove(c);
        foreach (var name in c.Items) space.Positions.Remove(name);
        Commit(space);
        return c.Items.Where(n => !IsSeparator(n)).ToList();
    }

    public void SetIconOptions(Space space, JsonElement msg)
    {
        var icons = space.Icons;
        if (msg.TryGetProperty("mode", out var mode) && mode.GetString() is "free" or "grid" or "auto")
            icons.Mode = mode.GetString()!;
        if (msg.TryGetProperty("size", out var size))
            icons.Size = Math.Clamp(size.GetInt32(), 24, 128);
        if (msg.TryGetProperty("show", out var show))
            icons.Show = show.GetBoolean();
        Commit(space);
    }

    public void SetMode(Space space, string mode) { space.Icons.Mode = mode; Commit(space); }
    public void SetSize(Space space, int size) { space.Icons.Size = Math.Clamp(size, 24, 128); Commit(space); }
    public void ToggleShowIcons(Space space) { space.Icons.Show = !space.Icons.Show; Commit(space); }
    public void ToggleShowContainers(Space space) { space.Icons.ShowContainers = !space.Icons.ShowContainers; Commit(space); }

    /// <summary>
    /// Like "Sort by" on the Windows desktop: changes the order and, outside auto-arrange,
    /// rearranges the loose icons once in that order.
    /// </summary>
    public void Sort(Space space, string? sort = null, bool? descending = null, bool? foldersFirst = null)
    {
        if (sort != null) space.Icons.Sort = sort;
        if (descending != null) space.Icons.Descending = descending.Value;
        if (foldersFirst != null) space.Icons.FoldersFirst = foldersFirst.Value;
        if (space.Icons.Mode != "auto") space.Positions.Clear();
        Commit(space);
    }

    private void Commit(Space space)
    {
        Store.Touch();
        app.Refresh(space);
    }
}
