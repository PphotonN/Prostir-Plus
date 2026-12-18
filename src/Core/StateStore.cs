using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prostir.Core;

public sealed class StateLoadException(string message) : Exception(message);

/// <summary>
/// Owns state.json: loading with backup recovery, versioned migration, and atomic, debounced saving.
/// Layout on disk (unchanged from 0.8):
///   &lt;root&gt;\state.json, state.json.bak, state.json.pre-schemaN
///   &lt;root&gt;\Prostir+\&lt;space id&gt;\Desktop   — the real files of each space
/// </summary>
public sealed class StateStore : IDisposable
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string stateFile;
    private readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 400 };

    public string Root { get; }
    public AppState Data { get; }

    public event Action? Changed;

    public StateStore(string root)
    {
        Root = root;
        stateFile = Path.Combine(root, "state.json");
        Directory.CreateDirectory(root);

        Data = LoadOrRecover();
        EnsureUsable();
        foreach (var space in Data.Spaces.Concat(Data.ArchivedSpaces))
        {
            // A desktops folder on a drive that is not connected right now must not be recreated
            // empty somewhere else: the space just shows nothing until the drive is back.
            try { if (Directory.Exists(Path.GetPathRoot(DesktopsBase))) Directory.CreateDirectory(Folder(space)); }
            catch (Exception ex) { Log.Error($"Desktop folder of {space.Name}", ex); }
        }
        SaveNow();

        saveTimer.Tick += (_, _) => { saveTimer.Stop(); SaveNow(); };
    }

    public string DefaultDesktopsBase => Path.Combine(Root, "Spaces");

    /// <summary>Folder holding every space's folder (see AppSettings.DesktopsFolder).</summary>
    public string DesktopsBase => string.IsNullOrWhiteSpace(Data.Settings.DesktopsFolder) ? DefaultDesktopsBase : Data.Settings.DesktopsFolder;

    public string Folder(Space space) => Path.Combine(DesktopsBase, space.Id, "Desktop");

    public Space? Find(string id) => Data.Spaces.FirstOrDefault(s => s.Id == id);

    public Space Get(string id) => Find(id) ?? throw new InvalidOperationException("Простір не знайдено.");

    public Space Create(string name)
    {
        var space = new Space { Name = string.IsNullOrWhiteSpace(name) ? "Новий простір" : name.Trim() };
        Data.Spaces.Add(space);
        Directory.CreateDirectory(Folder(space));
        Touch();
        return space;
    }

    /// <summary>Marks the state dirty: listeners are told now, the file is written shortly after.</summary>
    public void Touch()
    {
        Changed?.Invoke();
        saveTimer.Stop();
        saveTimer.Start();
    }

    public void SaveNow()
    {
        saveTimer.Stop();
        string tmp = stateFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Json));
        if (File.Exists(stateFile))
            File.Replace(tmp, stateFile, stateFile + ".bak", ignoreMetadataErrors: true);
        else
            File.Move(tmp, stateFile);
    }

    public void Dispose()
    {
        if (saveTimer.Enabled) SaveNow();
        saveTimer.Dispose();
    }

    // ---- loading -------------------------------------------------------------------------

    private AppState LoadOrRecover()
    {
        bool hasPrimary = File.Exists(stateFile), hasBackup = File.Exists(stateFile + ".bak");
        if (!hasPrimary && !hasBackup)
            return new AppState { SchemaVersion = AppState.CurrentSchema };

        var node = TryParse(stateFile);
        if (node == null)
        {
            node = TryParse(stateFile + ".bak");
            if (node == null)
                throw new StateLoadException(
                    "Файл налаштувань Prostir+ пошкоджений, і резервна копія теж. Жоден файл не змінено.\n\n" +
                    $"Відновіть state.json вручну в теці:\n{Root}");
            Log.Info("state.json unreadable, recovered from state.json.bak");
            if (hasPrimary) File.Copy(stateFile, stateFile + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        }

        int version = node["schemaVersion"]?.GetValue<int>() ?? 0;
        if (version > AppState.CurrentSchema)
            throw new StateLoadException("Ці налаштування створено новішою версією Prostir+. Жоден файл не змінено.");

        if (version < 4)
        {
            // Exact copy of what was on disk before the first migration to this schema.
            string backup = stateFile + ".pre-schema4";
            if (hasPrimary && !File.Exists(backup)) File.Copy(stateFile, backup);
            LegacyMigration.ToSchema4(node);
            Log.Info($"Migrated configuration from schema {version} to 4");
        }

        return node.Deserialize<AppState>(Json) ?? throw new StateLoadException("Не вдалося прочитати налаштування.");
    }

    private static JsonObject? TryParse(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var node = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
            return node?["spaces"] is JsonArray ? node : null;
        }
        catch (Exception ex)
        {
            Log.Error($"Parse {Path.GetFileName(file)}", ex);
            return null;
        }
    }

    private void EnsureUsable()
    {
        Data.SchemaVersion = AppState.CurrentSchema;
        // Default looks: once, from what the user already set up (the first zone, bar and widget found).
        Data.Settings.DefaultStyles ??= new[] { "zone", "bar", "widget" }.ToDictionary(kind => kind, kind =>
            Data.Spaces.SelectMany(s => s.Containers).FirstOrDefault(c => c?.Kind == kind && c.Style != null)?.Style.Copy() ?? new ContainerStyle());
        Data.Spaces.RemoveAll(s => s == null || !Guid.TryParseExact(s.Id, "N", out _));
        Data.ArchivedSpaces.RemoveAll(s => s == null || !Guid.TryParseExact(s.Id, "N", out _));
        if (Data.Spaces.Count == 0)
            Data.Spaces.Add(new Space { Name = "Головний" });

        foreach (var s in Data.Spaces.Concat(Data.ArchivedSpaces))
        {
            s.Icons ??= new IconLayout();
            s.Icons.Size = Math.Clamp(s.Icons.Size, 24, 128);
            s.Icons.Spacing = Math.Clamp(s.Icons.Spacing, 0, 48);
            if (s.Icons.Mode is not ("free" or "grid" or "auto")) s.Icons.Mode = "grid";
            // Windows file names are case-insensitive; the deserializer creates an ordinal dictionary.
            var positions = new Dictionary<string, Position>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, pos) in s.Positions ?? new())
                if (pos != null)
                {
                    pos.X = Math.Clamp(pos.X, 0, 1);
                    pos.Y = Math.Clamp(pos.Y, 0, 1);
                    if (pos.Ax is not ("l" or "c" or "r") || pos.Ay is not ("l" or "c" or "r")) pos.Ax = pos.Ay = null;
                    positions[name] = pos;
                }
            s.Positions = positions;
            s.Containers ??= new();
            s.Background ??= new BackgroundSettings();
            s.Appearance ??= new AppearanceSettings();
            // A file is shown in one container at most.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in s.Containers)
            {
                c.Items = (c.Items ?? new()).Where(seen.Add).ToList();
                c.Style ??= new ContainerStyle();
                c.Collapsed = false; // zones no longer fold up; one folded by an older version opens again
                if (c.Ax is not ("l" or "c" or "r") || c.Ay is not ("l" or "c" or "r")) c.Ax = c.Ay = null;
            }
        }
    }
}
