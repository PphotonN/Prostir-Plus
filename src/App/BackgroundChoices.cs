using System.Text.Json;
using System.Text.Json.Nodes;
using Prostir.Core;

namespace Prostir.App;

/// <summary>
/// The four kinds of background Settings offers — colour (solid or gradient), picture (one or a
/// slideshow), video and scene — with what each kind was last set to in a space (switching kinds
/// and back restores it) and a short list of recently used backgrounds of each kind.
/// </summary>
internal static class BackgroundChoices
{
    public static readonly string[] Groups = ["color", "image", "video", "scene"];
    private const int RecentCount = 8;

    public static string GroupOf(string type) => type switch
    {
        "solid" or "gradient" => "color",
        "image" or "slideshow" => "image",
        "video" => "video",
        "scene" => "scene",
        _ => "color",
    };

    /// <summary>The background without the per-kind memory: what a kind remembers and what recents keep.</summary>
    public static JsonElement Snapshot(BackgroundSettings bg)
    {
        var node = JsonSerializer.SerializeToNode(bg, StateStore.Json)!.AsObject();
        node.Remove("remembered");
        return JsonSerializer.SerializeToElement(node, StateStore.Json);
    }

    private static BackgroundSettings FromSnapshot(JsonElement snapshot, BackgroundSettings current)
    {
        var restored = snapshot.Deserialize<BackgroundSettings>(StateStore.Json) ?? new BackgroundSettings();
        restored.Remembered = current.Remembered;
        restored.Dim = current.Dim; // dimming belongs to the space, not to a kind
        return restored;
    }

    /// <summary>
    /// Switches a space to another kind: the current settings are remembered under their kind, and
    /// the new kind comes back as it was last left here (or sensible defaults). Returns true when
    /// the kind has no file yet, so the picker should open.
    /// </summary>
    public static bool SwitchGroup(Space space, string group)
    {
        var bg = space.Background;
        string from = GroupOf(bg.Type);
        if (from == group) return false;
        bg.Remembered ??= new();
        bg.Remembered[from] = Snapshot(bg);
        if (bg.Remembered.TryGetValue(group, out var saved))
        {
            space.Background = FromSnapshot(saved, bg);
        }
        else
        {
            // First time this kind is used here: its defaults (a blur or brightness set for a
            // picture does not carry over to a scene), keeping the space's colours and dimming.
            space.Background = new BackgroundSettings
            {
                Type = group switch { "color" => "gradient", "image" => "image", "video" => "video", _ => "scene" },
                Color = bg.Color, GradientType = bg.GradientType, Angle = bg.Angle, Stops = bg.Stops,
                Dim = bg.Dim, Remembered = bg.Remembered,
            };
        }
        return group is "image" or "video" && space.Background.Assets.Count == 0;
    }

    private static string Key(JsonElement s)
    {
        // Compact text, so a background read back from the (indented) state file matches a fresh one.
        string Str(string name) => s.TryGetProperty(name, out var v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : JsonSerializer.Serialize(v)) : "";
        string type = Str("type");
        return GroupOf(type) switch
        {
            "color" => type == "solid" ? $"solid|{Str("color")}" : $"gradient|{Str("gradientType")}|{Str("angle")}|{Str("stops")}",
            "scene" => $"scene|{Str("scene")}",
            _ => $"{type}|{Str("assets")}",
        };
    }

    // Edits that follow each other (a slider dragged, colours tried) replace one recent entry instead of filling the list.
    private static (string space, string group, DateTime at) lastRecord;

    /// <summary>Remembers the space's background among the recent ones of its kind.</summary>
    public static void Record(AppState data, Space space)
    {
        var bg = space.Background;
        if (bg.Type is "image" or "slideshow" or "video" && bg.Assets.Count == 0) return; // nothing chosen yet
        string group = GroupOf(bg.Type);
        var snapshot = Snapshot(bg);
        string key = Key(snapshot);
        var list = data.RecentBackgrounds.TryGetValue(group, out var l) ? l : data.RecentBackgrounds[group] = new();
        bool burst = lastRecord.space == space.Id && lastRecord.group == group && DateTime.UtcNow - lastRecord.at < TimeSpan.FromSeconds(8);
        // Colours tried one after another in the same edit leave only the last one.
        if (burst && group == "color" && list.Count > 0 && Key(list[0]) != key
            && list[0].TryGetProperty("type", out var top) && top.GetString() == bg.Type)
            list.RemoveAt(0);
        list.RemoveAll(e => Key(e) == key);
        list.Insert(0, snapshot);
        if (list.Count > RecentCount) list.RemoveRange(RecentCount, list.Count - RecentCount);
        lastRecord = (space.Id, group, DateTime.UtcNow);
    }

    public static bool RemoveRecent(AppState data, string group, int index)
    {
        if (!data.RecentBackgrounds.TryGetValue(group, out var list) || index < 0 || index >= list.Count) return false;
        list.RemoveAt(index);
        return true;
    }

    public static bool ApplyRecent(AppState data, Space space, string group, int index)
    {
        if (!data.RecentBackgrounds.TryGetValue(group, out var list) || index < 0 || index >= list.Count) return false;
        var bg = space.Background;
        string from = GroupOf(bg.Type);
        bg.Remembered ??= new();
        bg.Remembered[from] = Snapshot(bg);
        space.Background = FromSnapshot(list[index], bg);
        return true;
    }

    /// <summary>What Settings shows for the recents: the background itself plus a picture URL for media.</summary>
    public static object ForPage(AppState data) => Groups.ToDictionary(g => g, g =>
        (data.RecentBackgrounds.GetValueOrDefault(g) ?? new()).Select(s =>
        {
            var bg = s.Deserialize<BackgroundSettings>(StateStore.Json) ?? new();
            var urls = MediaLibrary.Urls(data, bg);
            string name = bg.Type == "scene"
                ? (bg.Scene.StartsWith("asset:") && data.MediaAssets.TryGetValue(bg.Scene[6..], out var a) ? a.Name : bg.Scene)
                : string.Join(", ", bg.Assets.Select(id => data.MediaAssets.TryGetValue(id, out var m) ? m.Name : "").Where(n => n.Length > 0));
            return new { background = s, thumb = bg.Type is "image" or "slideshow" ? urls.FirstOrDefault() : null, name, missing = bg.Type is "image" or "slideshow" or "video" && urls.Count == 0 };
        }).ToList());
}
