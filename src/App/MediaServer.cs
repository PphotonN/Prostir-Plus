using Microsoft.Web.WebView2.Core;
using Prostir.Core;

namespace Prostir.App;

internal static class MediaServer
{
    /// <summary>Background pictures and videos, with byte ranges so videos can seek and loop.</summary>
    public static async Task Serve(ProstirApp app, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var env = await app.WebEnvironment();
            string requested = new Uri(e.Request.Uri).AbsolutePath;
            string? path = requested.StartsWith("/preview/", StringComparison.Ordinal)
                ? app.PreviewFile(requested["/preview/".Length..].Split('/')[0])
                : requested.StartsWith("/scene/", StringComparison.Ordinal)
                    ? app.Scenes.Resolve(requested)
                    : MediaLibrary.Resolve(app.Store.Data, requested);
            if (path == null || !File.Exists(path))
            {
                e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }
            if (requested.StartsWith("/preview/", StringComparison.Ordinal))
            {
                // Small pictures that Prostir+ rewrites: served from memory so the file is never held open
                // (an open file cannot be replaced by the next capture).
                var bytes = new MemoryStream(await File.ReadAllBytesAsync(path));
                e.Response = env.CreateWebResourceResponse(bytes, 200, "OK", "Content-Type: image/jpeg\r\nCache-Control: no-cache");
                return;
            }
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous);
            long length = file.Length;
            string type = MediaLibrary.ContentType(path);
            string? range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
            var m = range == null ? null : System.Text.RegularExpressions.Regex.Match(range, @"bytes=(\d*)-(\d*)");
            if (m is { Success: true } && length > 0)
            {
                long start = m.Groups[1].Value.Length > 0 ? long.Parse(m.Groups[1].Value) : Math.Max(0, length - long.Parse(m.Groups[2].Value));
                long end = m.Groups[1].Value.Length > 0 && m.Groups[2].Value.Length > 0 ? long.Parse(m.Groups[2].Value) : length - 1;
                end = Math.Min(end, Math.Min(length - 1, start + (8L << 20) - 1)); // at most 8 MB a response
                if (start >= length) { file.Dispose(); e.Response = env.CreateWebResourceResponse(null, 416, "Range Not Satisfiable", $"Content-Range: bytes */{length}"); return; }
                file.Seek(start, SeekOrigin.Begin);
                e.Response = env.CreateWebResourceResponse(new RangeStream(file, end - start + 1), 206, "Partial Content",
                    $"Content-Type: {type}\r\nAccept-Ranges: bytes\r\nContent-Range: bytes {start}-{end}/{length}\r\nContent-Length: {end - start + 1}\r\nCache-Control: no-cache");
            }
            else
            {
                // Scene shaders are read with fetch() by Prostir+'s own pages, which needs CORS.
                bool text = type.StartsWith("text/", StringComparison.Ordinal);
                string extra = text ? $"Cache-Control: no-cache\r\nAccess-Control-Allow-Origin: https://{Desktop.DesktopWindow.AppHost}" : "Cache-Control: max-age=31536000, immutable";
                e.Response = env.CreateWebResourceResponse(file, 200, "OK",
                    $"Content-Type: {type}\r\nAccept-Ranges: bytes\r\nContent-Length: {length}\r\n{extra}");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Media request", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }
}
