using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Prostir.Core;

namespace Prostir.App;

/// <summary>
/// "Prostir.exe --uninstall [--quiet]": what Windows runs from Settings → Apps. Closes Prostir+,
/// removes what the installer added (start-with-Windows entry, Start menu shortcut, the Apps entry,
/// the program folder) and, only when the user agrees, the settings. The files on the spaces'
/// desktops are the user's own files and are never deleted; the last message says where they are.
/// </summary>
internal static class Uninstaller
{
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Prostir";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Prostir+";
    /// <summary>Written by the installer into the program folder; without it the folder is a build and is left alone.</summary>
    public const string Marker = "install.json";

    private static bool Uk => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "uk";
    private static string T(string uk, string en) => Uk ? uk : en;

    public static void Run(AppOptions options, string key)
    {
        string programDir = AppContext.BaseDirectory.TrimEnd('\\');
        bool installed = File.Exists(Path.Combine(programDir, Marker));
        string desktops = DesktopsFolder(options.DataRoot);

        if (!options.Quiet && Ask(T("Видалити Prostir+ з цього комп'ютера?\n\nФайли на робочих столах просторів не видаляються.",
                "Remove Prostir+ from this PC?\n\nThe files on your spaces' desktops are not deleted."), MessageBoxDefaultButton.Button1) != DialogResult.Yes)
            return;

        if (!SingleInstance.StopRunning(key, TimeSpan.FromSeconds(10)))
        {
            // Not answering (an old version without the exit signal, or hung): end it.
            foreach (var p in Process.GetProcessesByName("Prostir").Where(p => p.Id != Environment.ProcessId))
            {
                try { if (string.Equals(Path.GetDirectoryName(p.MainModule?.FileName), programDir, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(5000); } }
                catch { }
            }
        }

        Try(() =>
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (run?.GetValue(RunValue) != null) run.DeleteValue(RunValue);
        });
        Try(() => Autostart.Set(options, false)); // the sign-in task too
        Try(() => File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Prostir+.lnk")));
        Try(() => File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Prostir+.lnk")));
        if (installed) Try(() => Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false));

        bool removeData = !options.Quiet && Directory.Exists(options.DataRoot) && Ask(T(
            "Видалити також налаштування Prostir+ — простори, фони, сцени?\n\nНі — вони залишаться, і Prostir+ підхопить їх, якщо ви встановите його знову.",
            "Also remove the Prostir+ settings — spaces, backgrounds, scenes?\n\nNo — they stay, and Prostir+ picks them up if you install it again."), MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        if (removeData) RemoveData(options.DataRoot, desktops);

        if (!options.Quiet)
            MessageBox.Show(T($"Prostir+ видалено.\n\nФайли ваших просторів залишилися тут:\n{desktops}",
                $"Prostir+ was removed.\n\nThe files of your spaces are still here:\n{desktops}"),
                "Prostir+", MessageBoxButtons.OK, MessageBoxIcon.Information);

        // The program folder goes once this process has ended (it cannot delete its own exe).
        if (installed)
        {
            Try(() => Process.Start(new ProcessStartInfo("cmd.exe",
                $"/d /c timeout /t 3 /nobreak >nul & rmdir /s /q \"{programDir}\"")
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden }));
        }
    }

    /// <summary>Only what Prostir+ itself keeps there; the desktops folder (if inside) stays.</summary>
    private static void RemoveData(string root, string desktops)
    {
        string keep = Path.GetFullPath(desktops).TrimEnd('\\');
        foreach (string name in new[] { "Previews", "WebView", "Scenes" })
        {
            string dir = Path.Combine(root, name);
            if (!Path.GetFullPath(dir).TrimEnd('\\').Equals(keep, StringComparison.OrdinalIgnoreCase)) Try(() => Directory.Delete(dir, recursive: true));
        }
        foreach (string pattern in new[] { "state.json*", "prostir.log*", "running.marker" })
            foreach (string file in Directory.EnumerateFiles(root, pattern)) Try(() => File.Delete(file));
        // The folder itself only when nothing of the user's is left in it.
        Try(() => { if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root); });
    }

    private static string DesktopsFolder(string root)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path.Combine(root, "state.json")))?["settings"]?["desktopsFolder"] is JsonValue v
                && v.TryGetValue(out string? folder) && !string.IsNullOrWhiteSpace(folder))
                return folder;
        }
        catch { }
        return Path.Combine(root, "Spaces");
    }

    private static DialogResult Ask(string text, MessageBoxDefaultButton button) =>
        MessageBox.Show(text, "Prostir+", MessageBoxButtons.YesNo, MessageBoxIcon.Question, button);

    private static void Try(Action action)
    {
        try { action(); } catch (Exception ex) { Log.Info($"Uninstall step skipped: {ex.Message}"); }
    }
}
