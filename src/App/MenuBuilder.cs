using System.Diagnostics;
using Prostir.Desktop;
using Prostir.Shell;

namespace Prostir.App;

/// <summary>Prostir+'s own entries of the desktop context menu.</summary>
internal sealed class MenuBuilder(ProstirApp app)
{
    /// <summary>View, Sort by and Refresh — at the top, like on the Windows desktop.</summary>
    public IReadOnlyList<MenuEntry> ViewAndSort(DesktopWindow window, Point _)
    {
        var space = window.Space;
        var icons = space.Icons;
        var layout = app.Layout;
        string T(string key) => app.Text(key);

        var view = new List<MenuEntry>
        {
            new(T("large"), () => layout.SetSize(space, 64), icons.Size >= 60),
            new(T("medium"), () => layout.SetSize(space, 48), icons.Size is >= 40 and < 60),
            new(T("small"), () => layout.SetSize(space, 32), icons.Size < 40),
            MenuEntry.Separator,
            new(T("free"), () => layout.SetMode(space, "free"), icons.Mode == "free"),
            new(T("grid"), () => layout.SetMode(space, "grid"), icons.Mode == "grid"),
            new(T("auto"), () => layout.SetMode(space, "auto"), icons.Mode == "auto"),
            MenuEntry.Separator,
            new(T("showIcons"), () => layout.ToggleShowIcons(space), icons.Show),
            new(T("showContainers"), () => layout.ToggleShowContainers(space), icons.ShowContainers),
        };
        var sort = new List<MenuEntry>
        {
            new(T("byName"), () => layout.Sort(space, "name"), icons.Sort == "name"),
            new(T("bySize"), () => layout.Sort(space, "size"), icons.Sort == "size"),
            new(T("byType"), () => layout.Sort(space, "type"), icons.Sort == "type"),
            new(T("byModified"), () => layout.Sort(space, "modified"), icons.Sort == "modified"),
            MenuEntry.Separator,
            new(T("ascending"), () => layout.Sort(space, descending: false), !icons.Descending),
            new(T("descending"), () => layout.Sort(space, descending: true), icons.Descending),
            MenuEntry.Separator,
            new(T("foldersFirst"), () => layout.Sort(space, foldersFirst: !icons.FoldersFirst), icons.FoldersFirst),
        };
        return
        [
            new(T("view"), Children: view),
            new(T("sort"), Children: sort),
            new(T("refresh"), () => window.ShowSpace(space)),
        ];
    }

    /// <summary>Zones, bars and widgets to put on the desktop (sits next to Windows' "New").</summary>
    private List<MenuEntry> AddEntries(DesktopWindow window)
    {
        string T(string key) => app.Text(key);
        var add = new List<MenuEntry>
        {
            new(T("addZone"), () => window.CreateContainerAtCursor("zone")),
            new(T("addBar"), () => window.CreateContainerAtCursor("bar")),
            MenuEntry.Separator,
        };
        foreach (var type in LayoutService.WidgetSizes.Keys)
            add.Add(new(T("widget_" + type), () => window.CreateWidgetAtCursor(type)));
        return add;
    }

    /// <summary>Menu of a zone, bar or widget (right-click on it).</summary>
    public IReadOnlyList<MenuEntry> Container(DesktopWindow window, Core.Container c)
    {
        string T(string key) => app.Text(key);
        var space = window.Space;
        var layout = app.Layout;
        var lockEntry = new MenuEntry(T("lock"), () => layout.UpdateContainer(space, c.Id, x => x.Locked = !x.Locked), c.Locked);

        if (c.Kind == "widget")
        {
            var widget = new List<MenuEntry> { new(T("widgetSettings"), () => window.EditWidget(c.Id)) };
            if (c.Widget == "system") widget.Add(new(T("dockTab"), Children: DockEntries(layout, space, c)));
            return
            [
                ..widget,
                lockEntry,
                MenuEntry.Separator,
                new(T("deleteWidget"), () => window.DeleteContainer(c.Id)),
            ];
        }

        bool bar = c.Kind == "bar";
        var entries = new List<MenuEntry> { new(T("renameContainer"), () => window.BeginContainerRename(c.Id)) };
        if (bar)
        {
            entries.Add(new(T("addSeparator"), () => layout.UpdateContainer(space, c.Id, x => x.Items.Add(NewSeparator()))));
            entries.Add(new(T("vertical"), () => layout.UpdateContainer(space, c.Id,
                x => x.Orientation = x.Orientation == "vertical" ? "horizontal" : "vertical"), c.Orientation == "vertical"));
        }
        else
        {
            // How the zone lays out its files, and tidying it, in one place.
            var arrange = new List<MenuEntry>
            {
                new(T("arrangeGrid"), () => layout.UpdateContainer(space, c.Id, x => x.Arrange = "grid"), c.Arrange == "grid"),
                new(T("arrangeShelves"), () => layout.UpdateContainer(space, c.Id, x =>
                {
                    x.Arrange = "shelves";
                    if (!x.Items.Any(LayoutService.IsSeparator) && x.Items.Count > 1) x.Items.Insert(x.Items.Count / 2, NewSeparator());
                }), c.Arrange == "shelves"),
                new(T("arrangeList"), () => layout.UpdateContainer(space, c.Id, x => x.Arrange = "list"), c.Arrange == "list"),
                new(T("arrangeFree"), () => layout.UpdateContainer(space, c.Id, x => x.Arrange = "free"), c.Arrange == "free"),
                MenuEntry.Separator,
            };
            if (c.Arrange == "shelves") arrange.Add(new(T("addShelf"), () => layout.UpdateContainer(space, c.Id, x => x.Items.Add(NewSeparator()))));
            arrange.Add(new(T("arrangeZone"), () => layout.UpdateContainer(space, c.Id,
                x => x.Items.Sort(StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, true)))));
            entries.Add(new(T("zoneArrange"), Children: arrange));
            entries.Add(new(T("dockTab"), Children: DockEntries(layout, space, c)));
        }
        entries.Add(MenuEntry.Separator);
        entries.Add(new(T("containerLook"), () => window.EditContainerStyle(c.Id))); // header and title switches live there too
        entries.Add(lockEntry);
        entries.Add(MenuEntry.Separator);
        entries.Add(new(T(bar ? "deleteBar" : "deleteZone"), () => window.DeleteContainer(c.Id)));
        return entries;
    }

    /// <summary>A tab on a screen edge: the zone (or monitor) shows only its tab and slides out when it is clicked.</summary>
    private List<MenuEntry> DockEntries(LayoutService layout, Core.Space space, Core.Container c)
    {
        void Dock(string? edge) => layout.UpdateContainer(space, c.Id, x =>
        {
            x.Dock = edge;
            if (edge != null) x.DockAt ??= 0.4;
        });
        var dock = LayoutService.DockEdges.Select(e => new MenuEntry(app.Text("dock_" + e), () => Dock(e), c.Dock == e)).ToList();
        if (c.Dock != null) { dock.Add(MenuEntry.Separator); dock.Add(new(app.Text("dockNone"), () => Dock(null))); }
        return dock;
    }

    private static string NewSeparator() => "|" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>The Prostir+ submenu and system shortcuts — at the bottom.</summary>
    public IReadOnlyList<MenuEntry> SpaceEntries(DesktopWindow window)
    {
        string T(string key) => app.Text(key);
        // Simple list to switch, then what is done with spaces. Switching to the previous/next one is
        // the list itself and Win+Tab; managing them is Personalize — no duplicates here.
        var spaces = app.Store.Data.Spaces
            .Select(s => new MenuEntry(s.Name, () => app.Switch(window, s), s.Id == window.Space.Id))
            .ToList();
        spaces.Add(MenuEntry.Separator);
        spaces.Add(new MenuEntry(T("newSpace"), () => app.Switch(window, app.CreateSpace())));
        spaces.Add(new MenuEntry(T("overview") + (app.WinTabActive ? "\tWin+Tab" : ""), () => app.ShowOverview()));
        spaces.Add(MenuEntry.Separator);
        spaces.Add(new MenuEntry(T("openSpaceFolder"), () => Process.Start("explorer.exe", $"\"{window.Folder}\"")));
        spaces.Add(new MenuEntry(T("winDesktopFiles"), Children:
        [
            new(T("takeHere"), () => app.MoveWindowsDesktopFromMenu(window.Space, toSpace: true)),
            new(T("giveBack"), () => app.MoveWindowsDesktopFromMenu(window.Space, toSpace: false)),
        ]));

        return
        [
            new(T("addToDesktop"), Children: AddEntries(window)),
            MenuEntry.Separator,
            new(T("spaces"), Children: spaces),
            new(T("personalize") + "…", () => app.OpenSettings(window.Space.Id)),
            new(T("displaySettings"), () => OpenSettings("ms-settings:display")),
        ];
    }

    private static void OpenSettings(string uri) => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
}
