using System.Drawing.Imaging;
using System.Reflection;

namespace Prostir.App;

/// <summary>
/// The Prostir+ icon (Prostir.ico, drawn by tools\make-icon.ps1) for windows, the tray and
/// notifications. The same file is the exe's icon, so Explorer, Start and the taskbar match.
/// </summary>
internal static class AppIcon
{
    private static byte[]? data;

    private static Stream Open()
    {
        data ??= ReadResource();
        return new MemoryStream(data, writable: false);
    }

    private static byte[] ReadResource()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Prostir.ico")
            ?? throw new InvalidOperationException("Prostir.ico is not embedded");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>For Form.Icon: keeps every size, so Windows picks a sharp one for the title bar, taskbar and Alt+Tab.</summary>
    public static Icon Window() => new(Open());

    /// <summary>The notification-area icon at the size Windows uses for it; grey while Prostir+ is paused.</summary>
    public static Icon Tray(bool paused)
    {
        var size = SystemInformation.SmallIconSize;
        using var icon = new Icon(Open(), size);
        if (!paused) return (Icon)icon.Clone();

        using var color = icon.ToBitmap();
        using var grey = new Bitmap(color.Width, color.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(grey))
        {
            var matrix = new ColorMatrix(
            [
                [0.30f, 0.30f, 0.30f, 0, 0],
                [0.59f, 0.59f, 0.59f, 0, 0],
                [0.11f, 0.11f, 0.11f, 0, 0],
                [0, 0, 0, 0.75f, 0],
                [0.15f, 0.15f, 0.15f, 0, 1],
            ]);
            using var attributes = new ImageAttributes();
            attributes.SetColorMatrix(matrix);
            g.DrawImage(color, new Rectangle(0, 0, color.Width, color.Height), 0, 0, color.Width, color.Height, GraphicsUnit.Pixel, attributes);
        }
        IntPtr handle = grey.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { Interop.Win32.DestroyIcon(handle); }
    }
}
