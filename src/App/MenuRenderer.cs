using Prostir.Interop;

namespace Prostir.App;

/// <summary>The tray menu in the Windows 11 look: light or dark with the system, rounded highlight.</summary>
internal sealed class MenuRenderer : ToolStripProfessionalRenderer
{
    private readonly bool dark;
    private Color Back => dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(249, 249, 249);
    private Color Fore => dark ? Color.FromArgb(255, 255, 255) : Color.FromArgb(26, 26, 26);
    private Color Hover => dark ? Color.FromArgb(61, 61, 61) : Color.FromArgb(234, 234, 234);
    private Color Line => dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(220, 220, 220);

    public MenuRenderer() : base(new Colors(Theme.Dark))
    {
        dark = Theme.Dark;
        RoundedEdges = true;
    }

    public static void Apply(ContextMenuStrip menu)
    {
        var renderer = new MenuRenderer();
        menu.Renderer = renderer;
        menu.BackColor = renderer.Back;
        menu.ForeColor = renderer.Fore;
        menu.ShowImageMargin = false;
        menu.Padding = new Padding(4);
        foreach (ToolStripItem item in menu.Items)
        {
            item.ForeColor = renderer.Fore;
            if (item is ToolStripMenuItem) item.Padding = new Padding(6, 5, 6, 5);
        }
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Back);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Line);
        var r = e.AffectedBounds;
        e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var r = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        int d = 8;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        using var brush = new SolidBrush(Hover);
        g.FillPath(brush, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Fore : Color.Gray;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Line);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 4, y, e.Item.Width - 4, y);
    }

    private sealed class Colors(bool dark) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(249, 249, 249);
        public override Color MenuBorder => dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(220, 220, 220);
    }
}
