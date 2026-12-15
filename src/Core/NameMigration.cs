using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Prostir.Core;

/// <summary>
/// The app was called "Spaces by BakAI" before it became Prostir+. On the first start with an empty
/// data folder, the settings of the newest earlier version are copied over: the 0.9 preview
/// (%LOCALAPPDATA%\BakAI\Spaces-preview) or else 0.8 (%LOCALAPPDATA%\BakAI\Spaces). The old folder
/// is left exactly as it is, so the old version still runs. The desktops themselves are not moved:
/// when the old settings kept them in the old data folder, the new settings point there.
/// </summary>
internal static class NameMigration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string OldRunValue = "Spaces by BakAI";

    public static void Run(string newRoot)
    {
        if (File.Exists(Path.Combine(newRoot, "state.json"))) return;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (string old in new[] { Path.Combine(local, "BakAI", "Spaces-preview"), Path.Combine(local, "BakAI", "Spaces") })
        {
            string state = Path.Combine(old, "state.json");
            if (!File.Exists(state)) continue;
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(state), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
                if (root == null) continue;
                var settings = root["settings"] as JsonObject;
                if (settings == null) { settings = new JsonObject(); root["settings"] = settings; }
                string? folder = settings["desktopsFolder"]?.GetValue<string>();
                string oldDesktops = Path.Combine(old, "Spaces");
                if (string.IsNullOrWhiteSpace(folder) && Directory.Exists(oldDesktops)) settings["desktopsFolder"] = oldDesktops;

                Directory.CreateDirectory(newRoot);
                File.WriteAllText(Path.Combine(newRoot, "state.json"), root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                // The pre-rename copy stays next to it, like the backups before a schema change.
                File.Copy(state, Path.Combine(newRoot, "state.json.pre-prostir"), overwrite: true);
                string previews = Path.Combine(old, "Previews");
                if (Directory.Exists(previews))
                {
                    Directory.CreateDirectory(Path.Combine(newRoot, "Previews"));
                    foreach (string f in Directory.EnumerateFiles(previews))
                        File.Copy(f, Path.Combine(newRoot, "Previews", Path.GetFileName(f)), overwrite: true);
                }
                Log.Info($"Settings copied from {old} (the old folder is unchanged)");
                MoveAutostart(old);
                return;
            }
            catch (Exception ex)
            {
                Log.Error($"Copying settings from {old}", ex);
            }
        }
    }

    /// <summary>
    /// The 0.9 preview may have registered itself to start with Windows under the old name. That
    /// entry pointed at the preview build, which is now Prostir.exe; it is dropped, and the choice is
    /// kept in the new settings (the app registers itself under its own name on start).
    /// An entry of 0.8 (a different program) is left alone.
    /// </summary>
    private static void MoveAutostart(string oldRoot)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(OldRunValue) is not string command) return;
            if (!command.Contains("Spaces-preview", StringComparison.OrdinalIgnoreCase)) return;
            key.DeleteValue(OldRunValue);
            Log.Info("The old start-with-Windows entry of the preview was removed; Prostir+ registers its own");
        }
        catch (Exception ex)
        {
            Log.Error("Old autostart entry", ex);
        }
    }
}
