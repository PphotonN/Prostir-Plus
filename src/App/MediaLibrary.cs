using Prostir.Core;

namespace Prostir.App;

/// <summary>
/// Pictures, videos and picture folders used as backgrounds. Files stay where the user keeps them;
/// the page reaches them only through https://media.prostir.local/&lt;asset id&gt;[/&lt;file&gt;], and only
/// files that belong to a registered asset are ever served.
/// </summary>
internal static class MediaLibrary
{
    public const string Host = "media.prostir.local";

    public static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".avif", ".jfif"];
    public static readonly string[] VideoExtensions = [".mp4", ".webm", ".m4v", ".mov", ".mkv", ".ogv"];
    /// <summary>Scene files: a GLSL fragment shader with mainImage(out vec4, in vec2), as on Shadertoy.</summary>
    public static readonly string[] SceneExtensions = [".glsl", ".frag", ".fs", ".shader"];

    public static string KindOf(string path) =>
        Directory.Exists(path) ? "folder"
        : VideoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()) ? "video"
        : SceneExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()) ? "scene"
        : "image";

    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Registers a file or folder (or returns the existing asset for it).</summary>
    public static MediaAsset Add(AppState data, string path)
    {
        path = Path.GetFullPath(path);
        var existing = data.MediaAssets.Values.FirstOrDefault(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null) return existing;
        var asset = new MediaAsset { Name = Path.GetFileName(path.TrimEnd('\\')), Path = path, Kind = KindOf(path) };
        data.MediaAssets[asset.Id] = asset;
        return asset;
    }

    /// <summary>URLs the page needs for a background (missing files are skipped).</summary>
    public static List<string> Urls(AppState data, BackgroundSettings bg)
    {
        var urls = new List<string>();
        if (bg.Type == "scene")
        {
            if (bg.Scene.StartsWith("asset:", StringComparison.Ordinal)
                && data.MediaAssets.TryGetValue(bg.Scene[6..], out var scene) && scene.Kind == "scene" && File.Exists(scene.Path))
                urls.Add(Url(scene));
            return urls;
        }
        foreach (var id in bg.Assets)
        {
            if (!data.MediaAssets.TryGetValue(id, out var asset)) continue;
            switch (bg.Type)
            {
                case "image" when asset.Kind == "image" && File.Exists(asset.Path):
                case "video" when asset.Kind == "video" && File.Exists(asset.Path):
                    urls.Add(Url(asset));
                    return urls; // one picture or video
                case "slideshow" when asset.Kind == "image" && File.Exists(asset.Path):
                    urls.Add(Url(asset));
                    break;
                case "slideshow" when asset.Kind == "folder" && Directory.Exists(asset.Path):
                    try
                    {
                        urls.AddRange(Directory.EnumerateFiles(asset.Path).Where(IsImage)
                            .Order(StringComparer.CurrentCultureIgnoreCase).Take(2000)
                            .Select(f => Url(asset, Path.GetFileName(f))));
                    }
                    catch (Exception ex) { Log.Error($"Slideshow folder {asset.Path}", ex); }
                    break;
            }
        }
        return urls;
    }

    private static string Url(MediaAsset asset, string? file = null)
    {
        string stamp = "";
        try { stamp = File.GetLastWriteTimeUtc(file == null ? asset.Path : Path.Combine(asset.Path, file)).Ticks.ToString("x"); } catch { }
        return $"https://{Host}/{asset.Id}" + (file == null ? "" : "/" + Uri.EscapeDataString(file)) + $"?v={stamp}";
    }

    /// <summary>The file behind a media URL path, or null when it is not part of an asset.</summary>
    public static string? Resolve(AppState data, string absolutePath)
    {
        var parts = absolutePath.Split('/', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !data.MediaAssets.TryGetValue(parts[0], out var asset)) return null;
        if (parts.Length == 1) return asset.Kind is "image" or "video" or "scene" ? asset.Path : null;
        if (asset.Kind != "folder") return null;
        string name = Uri.UnescapeDataString(parts[1]);
        if (name.IndexOfAny(['\\', '/', ':']) >= 0 || name is "." or ".." || !IsImage(name)) return null;
        return Path.Combine(asset.Path, name);
    }

    public static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".jfif" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".avif" => "image/avif",
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        ".ogv" => "video/ogg",
        ".glsl" or ".frag" or ".fs" or ".shader" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };
}

/// <summary>A read-only window of a stream, for HTTP range responses (video seeking and looping).</summary>
internal sealed class RangeStream(Stream inner, long count) : Stream
{
    private readonly long length = count;
    private long remaining = count;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position { get => length - remaining; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (remaining <= 0) return 0;
        int n = inner.Read(buffer, offset, (int)Math.Min(count, remaining));
        remaining -= n;
        return n;
    }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}
