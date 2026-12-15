using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Prostir.Interop;

/// <summary>
/// Follows the Windows light/dark app theme for the parts Windows draws itself: popup menus
/// (the Explorer context menu and its submenus) and window title bars. Without this a Win32 app
/// gets light menus even when Windows is dark.
/// </summary>
internal static class Theme
{
    public static bool Dark
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
    }

    /// <summary>Call once at start and again when the theme changes.</summary>
    public static void ApplyToMenus()
    {
        try
        {
            SetPreferredAppMode(Dark ? 2 /* ForceDark */ : 3 /* ForceLight */);
            FlushMenuThemes();
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // Older Windows without these exports: menus stay in the classic light look.
        }
    }

    /// <summary>Dark or light title bar (Windows 10 2004+ and 11).</summary>
    public static void ApplyToTitleBar(IntPtr hwnd)
    {
        int dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
    }

    [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] private static extern void FlushMenuThemes();
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
