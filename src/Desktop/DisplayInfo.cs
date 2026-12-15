using Prostir.Interop;

namespace Prostir.Desktop;

/// <summary>A connected monitor with an id that stays the same across reconnects and reordering.</summary>
internal sealed record DisplayInfo(string Id, int Number, string Name, Screen Screen)
{
    public Rectangle Bounds => Screen.Bounds;
    public Rectangle WorkArea => Screen.WorkingArea;
    public bool Primary => Screen.Primary;

    /// <summary>
    /// False while Windows is still bringing the monitor up (connecting, waking): its interface
    /// path is not available yet and the id is only the adapter output name, which another
    /// monitor may get next time. Such a pass is not trusted for saving which space goes where.
    /// </summary>
    public bool Resolved => Id.StartsWith(@"\\?\", StringComparison.Ordinal);

    public static List<DisplayInfo> Enumerate()
    {
        var screens = Screen.AllScreens;
        var ids = screens.Select(Win32.MonitorId).ToArray();
        var list = new List<DisplayInfo>();
        for (int i = 0; i < screens.Length; i++)
        {
            // Two identical monitors on one adapter can report the same interface path; keep them apart.
            string id = ids.Count(x => x == ids[i]) > 1 ? ids[i] + "|" + screens[i].DeviceName : ids[i];
            list.Add(new DisplayInfo(id, 0, Win32.MonitorName(screens[i]), screens[i]));
        }
        // Number displays left to right, top to bottom, the way people read them.
        return list.OrderBy(d => d.Bounds.X).ThenBy(d => d.Bounds.Y)
            .Select((d, i) => d with { Number = i + 1 }).ToList();
    }

    /// <summary>Changes when monitors are added, removed, moved, resized or the taskbar moves.</summary>
    public static string Signature(IEnumerable<DisplayInfo> displays) =>
        string.Join(";", displays.Select(d => $"{d.Id}@{d.Bounds}/{d.WorkArea}"));
}
