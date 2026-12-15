using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Prostir.Core;

namespace Prostir.App;

/// <summary>
/// Updates from the project's GitHub Releases: looks for a newer release (at most once a day, and
/// when asked), downloads its Setup, checks the SHA-256 GitHub publishes for it, and runs it only
/// when the user presses "Update". Setup closes Prostir+, replaces the program and starts it again;
/// settings and spaces are untouched. The request carries no personal data, only a generic client name.
/// </summary>
internal sealed class Updater : IDisposable
{
    public const string Repository = "PphotonN/Prostir-Plus";
    public static string ReleasesPage => $"https://github.com/{Repository}/releases";

    // Tests point this at a local server (PROSTIR_DEVTOOLS=1 only).
    private static string LatestUrl =>
        Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1" && Environment.GetEnvironmentVariable("PROSTIR_UPDATE_URL") is { Length: > 0 } url
            ? url
            : $"https://api.github.com/repos/{Repository}/releases/latest";

    public sealed record Release(Version Version, string Tag, string Notes, string Page, string AssetName, string AssetUrl, long Size, string? Sha256);

    /// <summary>idle, checking, current, available, downloading, ready, failed, none (no releases yet).</summary>
    public string State { get; private set; } = "idle";
    public string? Message { get; private set; }
    public int Progress { get; private set; }
    public Release? Latest { get; private set; }
    public DateTime? LastCheck { get; private set; }
    public event Action? Changed;

    public static Version Current { get; } = Version.Parse(Application.ProductVersion.Split('+')[0]);

    private readonly HttpClient http;
    private readonly string folder;
    private string? downloaded;
    private CancellationTokenSource? cancel;

    public Updater(string dataRoot)
    {
        folder = Path.Combine(dataRoot, "Updates");
        http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Prostir-Plus-Updater/" + Current);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        CleanOld();
    }

    private void Set(string state, string? message = null)
    {
        State = state;
        Message = message;
        Changed?.Invoke();
    }

    public async Task CheckAsync(bool manual)
    {
        if (State is "checking" or "downloading") return;
        Set("checking");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var response = await http.GetAsync(LatestUrl, timeout.Token);
            LastCheck = DateTime.Now;
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) { Latest = null; Set("none"); return; }
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var release = Parse(doc.RootElement);
            if (release == null) { Latest = null; Set("none"); return; }
            Latest = release;
            if (release.Version <= Current) { Set("current"); return; }
            if (downloaded != null && File.Exists(downloaded) && downloaded.EndsWith(release.AssetName, StringComparison.OrdinalIgnoreCase)) Set("ready");
            else Set("available");
            Log.Info($"Update {release.Tag} available ({release.AssetName}, {release.Size / 1048576.0:0.0} MB)");
        }
        catch (Exception ex)
        {
            LastCheck = DateTime.Now;
            Log.Info($"Update check failed: {ex.Message}");
            Set("failed", manual ? ex is TaskCanceledException ? "timeout" : "network" : null);
        }
    }

    private static Release? Parse(JsonElement r)
    {
        if (r.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (r.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;
        string tag = r.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V').Split('-')[0], out var version)) return null;
        if (!r.TryGetProperty("assets", out var assets)) return null;
        foreach (var a in assets.EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            if (!name.StartsWith("Prostir-Setup", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            string? sha = a.TryGetProperty("digest", out var d) && d.GetString() is { } digest && digest.StartsWith("sha256:") ? digest[7..].ToLowerInvariant() : null;
            return new Release(version, tag,
                r.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
                r.TryGetProperty("html_url", out var page) ? page.GetString() ?? ReleasesPage : ReleasesPage,
                name, a.GetProperty("browser_download_url").GetString() ?? "", a.TryGetProperty("size", out var size) ? size.GetInt64() : 0, sha);
        }
        return null;
    }

    /// <summary>Downloads the Setup of the newer release and checks it; then it is ready to install.</summary>
    public async Task DownloadAsync()
    {
        if (Latest is not { } release || State is "downloading" or "checking") return;
        if (!Uri.TryCreate(release.AssetUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && !IsLocalTest(uri))) { Set("failed", "network"); return; }
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, release.AssetName);
        string part = target + ".part";
        cancel = new CancellationTokenSource();
        Progress = 0;
        Set("downloading");
        try
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? release.Size;
            using (var source = await response.Content.ReadAsStreamAsync(cancel.Token))
            using (var file = File.Create(part))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read, shown = -1;
                while ((read = await source.ReadAsync(buffer, cancel.Token)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), cancel.Token);
                    sha.AppendData(buffer, 0, read);
                    done += read;
                    int pct = total > 0 ? (int)(done * 100 / total) : 0;
                    if (pct != shown) { shown = pct; Progress = pct; Changed?.Invoke(); }
                }
                string hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (release.Sha256 != null && hash != release.Sha256)
                    throw new InvalidDataException("checksum");
                if (release.Size > 0 && done != release.Size) throw new InvalidDataException("size");
            }
            File.Move(part, target, overwrite: true);
            downloaded = target;
            Log.Info($"Update {release.Tag} downloaded{(release.Sha256 != null ? ", SHA-256 matches" : " (no checksum published)")}");
            Set("ready");
        }
        catch (Exception ex)
        {
            try { File.Delete(part); } catch { }
            Log.Info($"Update download failed: {ex.Message}");
            Set(ex is OperationCanceledException ? "available" : "failed", ex is InvalidDataException ? "checksum" : ex is OperationCanceledException ? null : "network");
        }
    }

    public void CancelDownload() => cancel?.Cancel();

    /// <summary>Runs the downloaded Setup silently; it closes Prostir+, updates it and starts it again.</summary>
    public bool Install()
    {
        if (State != "ready" || downloaded == null || !File.Exists(downloaded)) return false;
        Log.Info($"Installing update from {Path.GetFileName(downloaded)}");
        if (Environment.GetEnvironmentVariable("PROSTIR_UPDATE_DRYRUN") == "1") { Log.Info("Dry run: Setup not started"); return true; }
        Process.Start(new ProcessStartInfo(downloaded, "/S") { UseShellExecute = true });
        return true;
    }

    private static bool IsLocalTest(Uri uri) =>
        Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1" && uri.IsLoopback;

    /// <summary>Setups of earlier updates are no longer needed once that version runs.</summary>
    private void CleanOld()
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.GetFiles(folder)) { try { File.Delete(f); } catch { } }
        }
        catch { }
    }

    public void Dispose()
    {
        cancel?.Cancel();
        http.Dispose();
    }
}
