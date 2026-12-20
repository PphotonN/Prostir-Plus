using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Prostir.Core;

namespace Prostir.App;

/// <summary>One scene: a folder with scene.json and a GLSL shader (see docs/SCENES.md).</summary>
internal sealed record SceneInfo(string Key, string Folder, string Dir, bool Builtin, JsonObject Manifest, string? ShaderFile, string? PreviewFile, string? Error)
{
    public JsonArray Params => Manifest["params"] as JsonArray ?? new JsonArray();
}

/// <summary>
/// Scenes come from two places: the ones shipped with the app (&lt;app&gt;\scenes, key "builtin:&lt;folder&gt;")
/// and the ones the user adds (&lt;data&gt;\Scenes, key "pkg:&lt;folder&gt;"). A plain shader file chosen
/// with "Add a scene" stays where it is and is a media asset ("asset:&lt;id&gt;", no settings).
/// The user folder is watched: a scene an agent or editor writes there appears (and updates) at once.
/// Pages read scene files only through https://media.prostir.local/scene/&lt;b|u&gt;/&lt;folder&gt;/&lt;file&gt;.
/// </summary>
internal sealed class SceneLibrary : IDisposable
{
    public const int Format = 1;
    private static readonly Regex Identifier = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$");
    private static readonly Regex FolderName = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$");
    private static readonly string[] Reserved = ["iResolution", "iTime", "iTimeDelta", "iFrame", "iMouse", "iChannel0", "iChannel1", "iChannel2", "iChannel3", "mainImage", "main"];
    private static readonly string[] ParamTypes = ["float", "int", "bool", "color", "choice"];
    private static readonly string[] ServedExtensions = [".glsl", ".frag", ".fs", ".shader", ".png", ".jpg", ".jpeg", ".webp", ".json"];
    /// <summary>Earlier names of built-in scenes, kept so saved backgrounds still find them.</summary>
    private static readonly Dictionary<string, string> Aliases = new() { ["builtin:blobs"] = "builtin:droplets", ["builtin:grid"] = "builtin:neon-grid" };

    private readonly System.Windows.Forms.Timer debounce = new() { Interval = 350 };
    private FileSystemWatcher? watcher;
    private List<SceneInfo> scenes = new();

    public string BuiltinRoot { get; }
    public string UserRoot { get; }
    /// <summary>Raised on the UI thread after the user folder changed and the list was read again.</summary>
    public event Action? Changed;

    public SceneLibrary(string dataRoot, SynchronizationContext ui)
    {
        this.ui = ui;
        BuiltinRoot = Path.Combine(AppContext.BaseDirectory, "scenes");
        UserRoot = Path.Combine(dataRoot, "Scenes");
        debounce.Tick += (_, _) => { debounce.Stop(); Reload(); Changed?.Invoke(); };
        EnsureUserFolder(); // also starts watching it
        Reload();
    }

    public IReadOnlyList<SceneInfo> All => scenes;

    /// <summary>The last shader error the pages reported for each scene (compile or link log).</summary>
    private readonly Dictionary<string, string> runtimeErrors = new();

    public void ReportError(string key, string message)
    {
        if (key.Length == 0 || runtimeErrors.GetValueOrDefault(key) == message) return;
        runtimeErrors[key] = message;
        Log.Info($"Scene {key} does not compile: {message.Trim()}");
        Changed?.Invoke();
    }

    public static string Canonical(string key) => Aliases.GetValueOrDefault(key, key);

    public SceneInfo? Find(string key)
    {
        key = Canonical(key);
        return scenes.FirstOrDefault(s => s.Key == key);
    }

    public string DefaultKey => scenes.FirstOrDefault(s => s.Builtin && s.Error == null)?.Key ?? "builtin:waves";

    public void Reload()
    {
        var list = new List<SceneInfo>();
        list.AddRange(Read(BuiltinRoot, builtin: true));
        list.AddRange(Read(UserRoot, builtin: false));
        scenes = list;
        runtimeErrors.Clear(); // files changed: the pages compile again and report anew
    }

    private static IEnumerable<SceneInfo> Read(string root, bool builtin)
    {
        if (!Directory.Exists(root)) yield break;
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(root).Order(StringComparer.OrdinalIgnoreCase).ToList(); }
        catch (Exception ex) { Log.Error($"Scenes in {root}", ex); yield break; }
        foreach (string dir in dirs)
        {
            string folder = Path.GetFileName(dir);
            if (folder.StartsWith('_') || folder.StartsWith('.')) continue; // the template, work in progress
            if (!File.Exists(Path.Combine(dir, "scene.json"))) continue;
            yield return Load(dir, folder, builtin);
        }
    }

    /// <summary>Reads one scene folder. Problems are reported in Error rather than thrown, so the scene still shows (marked).</summary>
    private static SceneInfo Load(string dir, string folder, bool builtin)
    {
        string key = (builtin ? "builtin:" : "pkg:") + folder;
        var errors = new List<string>();
        JsonObject manifest;
        try
        {
            manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "scene.json")),
                documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                ?? throw new JsonException("scene.json is not an object");
        }
        catch (Exception ex)
        {
            return new SceneInfo(key, folder, dir, builtin, new JsonObject { ["name"] = folder }, null, null, "scene.json: " + ex.Message);
        }
        if (!FolderName.IsMatch(folder)) errors.Add("folder name: use letters, digits, '-', '_' or '.'");
        if (manifest["format"] is JsonValue f && f.TryGetValue(out int format) && format > Format)
            errors.Add($"format {format} needs a newer Prostir+");

        string shaderName = manifest["shader"]?.GetValue<string>() ?? "scene.glsl";
        string? shader = Inside(dir, shaderName);
        if (shader == null || !File.Exists(shader)) { errors.Add($"shader file '{shaderName}' not found"); shader = null; }
        string? preview = manifest["preview"] is JsonValue pv && pv.TryGetValue(out string? previewName) ? Inside(dir, previewName) : null;
        if (preview != null && !File.Exists(preview)) preview = null;

        // Settings: keep the valid ones, report the rest.
        var good = new JsonArray();
        if (manifest["params"] is JsonArray raw)
        {
            var seen = new HashSet<string>();
            foreach (var node in raw)
            {
                if (node is not JsonObject p) { errors.Add("a setting is not an object"); continue; }
                string id = p["id"]?.GetValue<string>() ?? "";
                string type = p["type"]?.GetValue<string>() ?? "";
                if (!Identifier.IsMatch(id) || id.StartsWith("gl_") || Reserved.Contains(id)) { errors.Add($"setting '{id}': not a usable GLSL name"); continue; }
                if (!ParamTypes.Contains(type)) { errors.Add($"setting '{id}': unknown type '{type}'"); continue; }
                if (!seen.Add(id)) { errors.Add($"setting '{id}': listed twice"); continue; }
                if (type == "choice" && (p["options"] as JsonArray)?.Count is not > 0) { errors.Add($"setting '{id}': a choice needs options"); continue; }
                good.Add(p.DeepClone());
            }
        }
        manifest["params"] = good;
        return new SceneInfo(key, folder, dir, builtin, manifest, shader, preview, errors.Count == 0 ? null : string.Join("; ", errors));
    }

    /// <summary>A file named in the manifest, only if it is inside the scene folder.</summary>
    private static string? Inside(string dir, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string full = Path.GetFullPath(Path.Combine(dir, name));
        string root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    // ---- what pages get -------------------------------------------------------------------------

    private static string Url(SceneInfo s, string file)
    {
        string stamp = "";
        try { stamp = File.GetLastWriteTimeUtc(file).Ticks.ToString("x"); } catch { }
        string relative = Path.GetRelativePath(s.Dir, file).Replace('\\', '/');
        return $"https://{MediaLibrary.Host}/scene/{(s.Builtin ? "b" : "u")}/{Uri.EscapeDataString(s.Folder)}/{string.Join('/', relative.Split('/').Select(Uri.EscapeDataString))}?v={stamp}";
    }

    /// <summary>The scene list for the settings page.</summary>
    public object Describe(SceneInfo s) => new
    {
        key = s.Key,
        builtin = s.Builtin,
        name = s.Manifest["name"]?.DeepClone() ?? s.Folder,
        description = s.Manifest["description"]?.DeepClone(),
        author = s.Manifest["author"]?.DeepClone(),
        thumb = s.Manifest["thumb"]?.DeepClone(),
        // "heavy": true — the scene asks a lot of the graphics card; the library says so on its tile.
        heavy = s.Manifest["heavy"] is JsonValue hv && hv.TryGetValue(out bool isHeavy) && isHeavy,
        preview = s.PreviewFile == null ? null : Url(s, s.PreviewFile),
        @params = s.Params.DeepClone(),
        folder = s.Dir,
        error = s.Error ?? runtimeErrors.GetValueOrDefault(s.Key),
    };

    /// <summary>What a page needs to draw a scene background (null: nothing to draw, the colour shows).</summary>
    public object? ForBackground(AppState data, BackgroundSettings bg)
    {
        if (bg.Type != "scene") return null;
        string key = Canonical(bg.Scene);
        if (key.StartsWith("asset:", StringComparison.Ordinal))
        {
            var urls = MediaLibrary.Urls(data, bg);
            return urls.Count == 0 ? null : new { key, shader = urls[0], @params = new JsonArray() };
        }
        var s = Find(key);
        if (s?.ShaderFile == null) return null;
        // "audio": true — the scene moves with the music (iAudio, see scenes/README.md).
        bool audio = s.Manifest["audio"] is JsonValue a && a.TryGetValue(out bool on) && on;
        return new { key = s.Key, shader = Url(s, s.ShaderFile), @params = s.Params.DeepClone(), audio };
    }

    /// <summary>The file behind /scene/&lt;b|u&gt;/&lt;folder&gt;/&lt;file&gt;, or null.</summary>
    public string? Resolve(string absolutePath)
    {
        var parts = absolutePath.Split('/', 5, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || parts[0] != "scene") return null;
        string folder = Uri.UnescapeDataString(parts[2]);
        var s = scenes.FirstOrDefault(x => x.Builtin == (parts[1] == "b") && x.Folder == folder);
        if (s == null) return null;
        string? file = Inside(s.Dir, Uri.UnescapeDataString(parts[3]));
        return file != null && ServedExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()) ? file : null;
    }

    // ---- adding and removing ----------------------------------------------------------------------

    /// <summary>
    /// Adds a scene package: a .zip, a scene.json (its folder is copied) or a scene folder. The
    /// copy goes into the user folder; returns its key. Throws InvalidDataException with a message
    /// for the user when the package is not usable.
    /// </summary>
    public string Install(string path)
    {
        EnsureUserFolder();
        string source = path;
        string? temp = null;
        try
        {
            if (File.Exists(path) && Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                temp = Path.Combine(UserRoot, "_incoming-" + Guid.NewGuid().ToString("N")[..8]);
                ZipFile.ExtractToDirectory(path, temp);
                source = FindPackage(temp) ?? throw new InvalidDataException("scene.json not found in the archive");
            }
            else if (File.Exists(path) && Path.GetFileName(path).Equals("scene.json", StringComparison.OrdinalIgnoreCase))
                source = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(source) || !File.Exists(Path.Combine(source, "scene.json")))
                throw new InvalidDataException("scene.json not found");

            // Already in the user folder (an agent wrote it there): nothing to copy.
            if (Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(source).TrimEnd('\\'))!).TrimEnd('\\')
                .Equals(Path.GetFullPath(UserRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                Reload();
                return "pkg:" + Path.GetFileName(source.TrimEnd('\\'));
            }

            var probe = Load(source, "probe", builtin: false);
            if (probe.ShaderFile == null) throw new InvalidDataException(probe.Error ?? "no shader");
            long size = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            if (size > 64L << 20) throw new InvalidDataException("the package is larger than 64 MB");

            string wanted = probe.Manifest["id"] is JsonValue v && v.TryGetValue(out string? id) && FolderName.IsMatch(id)
                ? id
                : Slug(Path.GetFileNameWithoutExtension(path.TrimEnd('\\')));
            string target = Path.Combine(UserRoot, wanted);
            for (int n = 2; Directory.Exists(target); n++) target = Path.Combine(UserRoot, $"{wanted}-{n}");
            CopyDirectory(source, target);
            Log.Info($"Scene added: {path} → {target}");
            Reload();
            return "pkg:" + Path.GetFileName(target);
        }
        finally
        {
            if (temp != null) try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    private static string? FindPackage(string root)
    {
        if (File.Exists(Path.Combine(root, "scene.json"))) return root;
        var inner = Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, "scene.json"))).ToList();
        return inner.Count == 1 ? inner[0] : null;
    }

    private static string Slug(string name)
    {
        string s = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9._-]+", "-").Trim('-', '.');
        return s.Length == 0 ? "scene" : s.Length > 48 ? s[..48] : s;
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.EnumerateFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (string dir in Directory.EnumerateDirectories(from))
            CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    /// <summary>
    /// Creates the user scene folder with the guide for authors (people and AI agents) and the
    /// template next to it. Existing files are not overwritten.
    /// </summary>
    public void EnsureUserFolder()
    {
        Directory.CreateDirectory(UserRoot);
        try
        {
            string guide = Path.Combine(BuiltinRoot, "README.md");
            if (File.Exists(guide) && !File.Exists(Path.Combine(UserRoot, "README.md")))
                File.Copy(guide, Path.Combine(UserRoot, "README.md"));
            string template = Path.Combine(BuiltinRoot, "_template");
            if (Directory.Exists(template) && !Directory.Exists(Path.Combine(UserRoot, "_template")))
                CopyDirectory(template, Path.Combine(UserRoot, "_template"));
        }
        catch (Exception ex) { Log.Error("Scene folder guide", ex); }
        Watch();
    }

    private void Watch()
    {
        if (watcher != null || !Directory.Exists(UserRoot)) return;
        try
        {
            watcher = new FileSystemWatcher(UserRoot)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            FileSystemEventHandler changed = (_, e) => Poke(e.FullPath);
            watcher.Changed += changed;
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Renamed += (_, e) => Poke(e.FullPath);
        }
        catch (Exception ex) { Log.Error("Watching scenes", ex); }
    }

    private readonly SynchronizationContext ui;

    private void Poke(string path)
    {
        if (path.Contains("\\_incoming-", StringComparison.Ordinal)) return;
        ui.Post(_ => { debounce.Stop(); debounce.Start(); }, null);
    }

    public void Dispose()
    {
        watcher?.Dispose();
        debounce.Dispose();
    }
}
