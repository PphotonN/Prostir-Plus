using Microsoft.Win32;
using Prostir.Core;

namespace Prostir.App;

/// <summary>Start with Windows through the per-user Run key (no admin rights, no scheduled task).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Prostir+";

    private static string Command(AppOptions options)
    {
        string command = $"\"{Environment.ProcessPath}\"";
        if (!string.Equals(options.DataRoot, AppOptions.DefaultDataRoot, StringComparison.OrdinalIgnoreCase))
            command += $" --data \"{options.DataRoot}\"";
        return command;
    }

    public static bool IsEnabled(AppOptions options)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string value && string.Equals(value, Command(options), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Any start-with-Windows entry of Prostir+, wherever it points (an installed copy or a build).</summary>
    public static bool Registered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) != null;
    }

    public static void Set(AppOptions options, bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command(options));
        else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName);
        Log.Info($"Start with Windows: {enabled}");
    }
}
