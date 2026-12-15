using System.Text.Json.Nodes;

namespace Prostir.Core;

/// <summary>
/// Converts a 0.8.x configuration (schema 0–3) to schema 4 in place.
/// Nothing is dropped: every legacy property that schema 4 replaces is moved under "legacy"
/// on the same object, so it stays available for recovery and for the scene importer.
/// </summary>
public static class LegacyMigration
{
    public static void ToSchema4(JsonObject root)
    {
        var settings = root["settings"] as JsonObject ?? new JsonObject();
        MoveTo(root, settings, "replaceWinTab");
        MoveTo(root, settings, "startWithWindows");
        MoveTo(root, settings, "pauseOnCover");
        MoveTo(root, settings, "managerTheme");
        root["settings"] = settings;

        foreach (var list in new[] { "spaces", "archivedSpaces" })
            if (root[list] is JsonArray spaces)
                foreach (var space in spaces.OfType<JsonObject>())
                    MigrateSpace(space);

        root["schemaVersion"] = 4;
    }

    private static void MigrateSpace(JsonObject space)
    {
        var legacy = space["legacy"] as JsonObject ?? new JsonObject();

        // Icon layout: 0.8 kept these as loose fields on the space.
        string mode = Str(space["iconMode"]) ?? "free";
        var icons = new JsonObject
        {
            ["mode"] = mode is "grid" or "auto" ? mode : "free", // 0.8 "zones" mode = free icons plus zones
            ["sort"] = Str(space["iconSort"]) ?? "name",
            ["descending"] = space["sortDescending"]?.DeepClone() ?? false,
            ["size"] = space["iconSize"]?.DeepClone() ?? 48,
            ["spacing"] = space["iconSpacing"]?.DeepClone() ?? 8,
            ["show"] = space["showIcons"]?.DeepClone() ?? true,
            ["showContainers"] = space["showGroups"]?.DeepClone() ?? true,
        };
        space["icons"] = icons;

        // Zones and bars: iconZones + zoneAssignments (file → zone) become containers with ordered members.
        var containers = new JsonArray();
        var assignments = space["zoneAssignments"] as JsonObject;
        if (space["iconZones"] is JsonArray zones)
        {
            foreach (var zone in zones.OfType<JsonObject>())
            {
                string id = Str(zone["id"]) ?? Guid.NewGuid().ToString("N");
                var members = new List<string>();
                if (zone["order"] is JsonArray order)
                    members.AddRange(order.Select(Str).OfType<string>());
                if (assignments != null)
                    foreach (var (file, zoneId) in assignments)
                        if (Str(zoneId) == id && !members.Contains(file, StringComparer.OrdinalIgnoreCase))
                            members.Add(file);

                var c = new JsonObject
                {
                    ["id"] = id,
                    ["kind"] = Str(zone["kind"]) == "bar" ? "bar" : "zone",
                    ["name"] = Str(zone["name"]) ?? "Зона",
                    ["x"] = zone["x"]?.DeepClone() ?? .04,
                    ["y"] = zone["y"]?.DeepClone() ?? .04,
                    ["width"] = zone["width"]?.DeepClone() ?? .29,
                    ["height"] = zone["height"]?.DeepClone() ?? .42,
                    ["orientation"] = Str(zone["orientation"]) ?? "horizontal",
                    ["collapsed"] = zone["collapsed"]?.DeepClone() ?? false,
                    ["locked"] = zone["locked"]?.DeepClone() ?? false,
                    ["showTitle"] = zone["showTitle"]?.DeepClone() ?? true,
                    ["items"] = new JsonArray(members.Select(m => (JsonNode)m).ToArray()),
                    ["legacy"] = zone.DeepClone(),
                };
                containers.Add(c);
            }
        }
        space["containers"] = containers;

        // Background: in 0.8, "enabled": false meant "use the space colour / built-in scene".
        if (space["background"] is JsonObject bg && bg["enabled"]?.GetValue<bool>() == false)
        {
            legacy["background"] = bg.DeepClone();
            space["background"] = new JsonObject
            {
                ["type"] = "solid",
                ["color"] = Str(space["color"]) ?? "#1b2a4a",
            };
        }

        foreach (var key in new[]
                 {
                     "iconMode", "iconSort", "sortDescending", "iconSize", "iconSpacing", "showIcons", "showGroups",
                     "iconAnchor", "iconZones", "zoneAssignments", "scene", "color", "layout", "fps", "accent", "zoom",
                     "interactive", "previousPersonalization",
                 })
            MoveTo(space, legacy, key);

        if (legacy.Count > 0) space["legacy"] = legacy;
    }

    private static void MoveTo(JsonObject from, JsonObject to, string key)
    {
        if (!from.ContainsKey(key)) return;
        var value = from[key];
        from.Remove(key);
        if (!to.ContainsKey(key)) to[key] = value;
    }

    private static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
