using System.Text.Json;

namespace Prostir.Desktop;

/// <summary>
/// Hit-test map of the desktop page (icons, zones, bars) in CSS pixels. The page sends it after
/// every render, because OLE asks for drop effects synchronously and cannot wait for the page.
/// </summary>
internal sealed class DropRegions
{
    private readonly record struct Box(float X, float Y, float W, float H)
    {
        public bool Contains(PointF p) => p.X >= X && p.Y >= Y && p.X < X + W && p.Y < Y + H;
    }

    private readonly List<(Box Box, string Name)> items = new();
    private readonly List<(Box Box, string Id)> containers = new();

    public static DropRegions Empty { get; } = new();

    public static DropRegions Parse(JsonElement msg)
    {
        var result = new DropRegions();
        static Box BoxOf(JsonElement e) => new(e.GetProperty("x").GetSingle(), e.GetProperty("y").GetSingle(),
            e.GetProperty("w").GetSingle(), e.GetProperty("h").GetSingle());
        foreach (var e in msg.GetProperty("items").EnumerateArray())
            result.items.Add((BoxOf(e), e.GetProperty("name").GetString()!));
        foreach (var e in msg.GetProperty("containers").EnumerateArray())
            result.containers.Add((BoxOf(e), e.GetProperty("id").GetString()!));
        return result;
    }

    /// <summary>The icon under the point wins; it also carries the zone it sits in. Dragged icons are skipped.</summary>
    public DropRegion Hit(PointF p, IEnumerable<string>? exclude)
    {
        var skip = exclude?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? container = null;
        foreach (var (box, id) in containers)
            if (box.Contains(p)) { container = id; break; }
        foreach (var (box, name) in items)
            if (box.Contains(p) && skip?.Contains(name) != true) return new DropRegion("item", name, container);
        return container != null ? new DropRegion("container", null, container) : DropRegion.Background;
    }
}
