using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Prostir.Core;
using Prostir.Desktop;
using Windows.Media.Control;

namespace Prostir.App;

/// <summary>
/// Live data for desktop widgets: system load (CPU, memory, disks, network, battery) and what is
/// playing (Windows media sessions). Nothing is measured or listened to unless a desktop shows a
/// widget that needs it and is not hidden: each page says what it needs ("widgetSubscribe") and
/// the feed runs at the fastest interval asked for, and stops when nobody asks.
/// </summary>
internal sealed class WidgetFeeds : IDisposable
{
    private readonly SynchronizationContext ui;
    private readonly Dictionary<DesktopWindow, (int SystemMs, bool Media, HashSet<string> Metrics, bool Level)> wants = new();
    private readonly System.Windows.Forms.Timer levelTimer = new() { Interval = 50 };
    private readonly AudioLevel audio = new();
    private readonly System.Windows.Forms.Timer timer = new();

    public WidgetFeeds(SynchronizationContext ui)
    {
        this.ui = ui;
        timer.Tick += (_, _) => SampleSystem();
        levelTimer.Tick += (_, _) => PushLevel();
    }

    /// <summary>What one desktop needs now; 0 / false = nothing (hidden, or no such widget).</summary>
    public void Subscribe(DesktopWindow window, int systemMs, bool media, IEnumerable<string>? metrics = null, bool level = false)
    {
        systemMs = systemMs <= 0 ? 0 : Math.Clamp(systemMs, 1000, 60000);
        if (systemMs == 0 && !media) wants.Remove(window);
        else wants[window] = (systemMs, media, new HashSet<string>(metrics ?? Array.Empty<string>(), StringComparer.Ordinal), media && level);
        ApplyLevel();
        ApplySystem();
        ApplyMedia();
        // A page that just asked gets the latest data at once instead of after the next interval.
        if (systemMs > 0 && lastSystem != null) window.Push(new { type = "widgetData", system = lastSystem });
        if (media && wants.ContainsKey(window)) window.Push(new { type = "widgetData", media = lastMedia });
    }

    public void Forget(DesktopWindow window)
    {
        if (!wants.Remove(window)) return;
        ApplyLevel();
        ApplySystem();
        ApplyMedia();
    }

    // ---- sound level (the equalizer) ----------------------------------------------------------

    /// <summary>20 times a second (10 in power saver) while a visible equalizer asks and something plays; otherwise off.</summary>
    private bool saver;

    /// <summary>Power saver: readings at most every 5 s, the sound level 10 times a second.</summary>
    public void SetSaver(bool on)
    {
        if (saver == on) return;
        saver = on;
        levelTimer.Interval = on ? 100 : 50;
        ApplySystem();
    }

    private void ApplyLevel()
    {
        bool playing = lastMedia != null && (bool)(lastMedia.GetType().GetProperty("playing")?.GetValue(lastMedia) ?? false);
        bool needed = playing && wants.Values.Any(w => w.Level);
        if (needed && !levelTimer.Enabled) levelTimer.Start();
        else if (!needed && levelTimer.Enabled) { levelTimer.Stop(); audio.Dispose(); }
    }

    private void PushLevel()
    {
        var (peak, left, right) = audio.Read();
        var message = new { type = "widgetData", level = new[] { Math.Round(peak, 3), Math.Round(left, 3), Math.Round(right, 3) } };
        foreach (var (w, want) in wants.ToArray())
            if (want.Level) w.Push(message);
    }

    // ---- system ------------------------------------------------------------------------------

    private object? lastSystem;
    private ulong lastIdle, lastTotal;
    private long lastRx, lastTx;
    private DateTime lastNetAt, lastDisksAt;
    private object[] disks = [];

    private void ApplySystem()
    {
        int interval = wants.Values.Where(w => w.SystemMs > 0).Select(w => w.SystemMs).DefaultIfEmpty(0).Min();
        if (interval > 0 && saver) interval = Math.Max(interval, 5000);
        if (interval == 0)
        {
            timer.Stop();
            perf?.Dispose();
            perf = null;
            perfKey = "";
            lastTotal = 0; // the next start measures CPU afresh
            lastNetAt = default;
            return;
        }
        if (!timer.Enabled || timer.Interval != interval)
        {
            timer.Interval = interval;
            if (!timer.Enabled) { SampleSystem(); timer.Start(); }
        }
    }

    // Performance counters cost a little, so they exist only for the readings someone shows.
    private PerfCounters? perf;
    private string perfKey = "";
    private List<GpuAdapters.Adapter>? adapters;
    private const string CoresPath = @"\Processor Information(*)\% Processor Utility";
    private const string PerfPath = @"\Processor Information(_Total)\% Processor Performance";
    private const string FreqPath = @"\Processor Information(_Total)\Processor Frequency";
    private const string GpuPath = @"\GPU Engine(*)\Utilization Percentage";
    private const string VramPath = @"\GPU Adapter Memory(*)\Dedicated Usage";

    private void PreparePerf(HashSet<string> m)
    {
        var paths = new List<string>();
        if (m.Contains("cores")) paths.Add(CoresPath);
        if (m.Contains("freq")) { paths.Add(PerfPath); paths.Add(FreqPath); }
        if (m.Contains("gpu")) paths.Add(GpuPath);
        if (m.Contains("vram")) paths.Add(VramPath);
        string key = string.Join("|", paths);
        if (key == perfKey) return;
        perfKey = key;
        perf?.Dispose();
        perf = null;
        if (paths.Count == 0) return;
        perf = new PerfCounters();
        foreach (var path in paths) if (!perf.Add(path)) Log.Info($"Performance counter not available: {path} (0x{perf.LastError:x8})");
        perf.Collect(); // rates start from here
    }

    private void SampleSystem()
    {
        try
        {
            var metrics = wants.Values.Where(w => w.SystemMs > 0).SelectMany(w => w.Metrics).ToHashSet(StringComparer.Ordinal);
            bool all = metrics.Count == 0; // an older page that doesn't say: the basic set
            bool Want(string name) => all ? name is "cpu" or "ram" or "disks" or "net" or "battery" : metrics.Contains(name);
            PreparePerf(all ? new HashSet<string>() : metrics);
            perf?.Collect();

            double? cpu = null;
            if (Want("cpu") && GetSystemTimes(out long idle, out long kernel, out long user))
            {
                ulong total = (ulong)(kernel + user), idleNow = (ulong)idle; // kernel time includes idle time
                if (lastTotal != 0 && total > lastTotal)
                    cpu = Math.Clamp(100.0 * (1 - (double)(idleNow - lastIdle) / (total - lastTotal)), 0, 100);
                (lastIdle, lastTotal) = (idleNow, total);
            }

            double[]? cores = null;
            if (Want("cores") && perf != null)
            {
                var list = perf.Values(CoresPath).Where(v => !v.Name.Contains('_'))
                    .OrderBy(v => v.Name.Split(',') is [var g, var c] && int.TryParse(g, out var gi) && int.TryParse(c, out var ci) ? gi * 4096 + ci : 0)
                    .Select(v => Math.Round(Math.Clamp(v.Value, 0, 100), 1)).ToArray();
                cores = list.Length > 0 ? list : null;
            }

            double? freq = null;
            if (Want("freq") && perf?.Value(FreqPath) is double mhz && mhz > 0)
                freq = Math.Round(mhz * (perf.Value(PerfPath) ?? 100) / 100 / 1000, 2);

            // Every graphics card on its own (a laptop's integrated and discrete one, say), as Task
            // Manager counts it: per engine type the processes add up; the busiest engine is the load.
            object[]? gpus = null;
            if ((Want("gpu") || Want("vram")) && perf != null)
            {
                adapters ??= GpuAdapters.List();
                var engines = Want("gpu") ? perf.Values(GpuPath) : new();
                var memory = Want("vram") ? perf.Values(VramPath) : new();
                var found = adapters.Select(a => (object)new
                {
                    name = ShortGpuName(a.Name),
                    load = Want("gpu")
                        ? Math.Round(Math.Clamp(engines.Where(e => e.Name.Contains("luid_" + a.Luid, StringComparison.OrdinalIgnoreCase))
                            .GroupBy(e => Part(e.Name, "engtype_", 1)).Select(g => g.Sum(e => e.Value)).DefaultIfEmpty(0).Max(), 0, 100), 1)
                        : (double?)null,
                    vram = Want("vram")
                        ? (long?)memory.Where(m => m.Name.Contains("luid_" + a.Luid, StringComparison.OrdinalIgnoreCase)).Sum(m => m.Value)
                        : null,
                    vramTotal = a.Memory,
                }).ToArray();
                gpus = found.Length > 0 ? found : null;
            }

            var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            bool memOk = (Want("ram") || Want("commit")) && GlobalMemoryStatusEx(ref mem);
            object? ram = memOk && Want("ram") ? new { used = (long)(mem.TotalPhys - mem.AvailPhys), total = (long)mem.TotalPhys } : null;
            object? commit = memOk && Want("commit") ? new { used = (long)(mem.TotalPageFile - mem.AvailPageFile), total = (long)mem.TotalPageFile } : null;

            var now = DateTime.UtcNow;
            object? net = null;
            if (Want("net"))
            {
                long rx = 0, tx = 0;
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up
                        || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    try
                    {
                        var stats = nic.GetIPStatistics();
                        rx += stats.BytesReceived;
                        tx += stats.BytesSent;
                    }
                    catch (NetworkInformationException) { }
                }
                if (lastNetAt != default)
                {
                    double seconds = Math.Max(0.2, (now - lastNetAt).TotalSeconds);
                    net = new { down = Math.Max(0, (rx - lastRx) / seconds), up = Math.Max(0, (tx - lastTx) / seconds) };
                }
                (lastRx, lastTx, lastNetAt) = (rx, tx, now);
            }
            else lastNetAt = default;

            // Free space changes slowly: every 30 s is plenty.
            if (Want("disks") && (now - lastDisksAt).TotalSeconds >= 30)
            {
                lastDisksAt = now;
                disks = DriveInfo.GetDrives()
                    .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                    .Select(d => (object)new { name = d.Name.TrimEnd('\\'), label = d.VolumeLabel, used = d.TotalSize - d.TotalFreeSpace, total = d.TotalSize })
                    .ToArray();
            }

            object? battery = null;
            if (Want("battery"))
            {
                var power = SystemInformation.PowerStatus;
                if (!power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery) && power.BatteryLifePercent <= 1.0f)
                    battery = new
                    {
                        percent = Math.Round(power.BatteryLifePercent * 100),
                        plugged = power.PowerLineStatus == PowerLineStatus.Online,
                        charging = power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.Charging),
                        remaining = power.BatteryLifeRemaining > 0 ? power.BatteryLifeRemaining : (int?)null,
                    };
            }

            lastSystem = new
            {
                cpu, cores, freq, gpus, ram, commit, net,
                disks = Want("disks") ? disks : null,
                battery,
                uptime = Want("uptime") ? Environment.TickCount64 / 1000 : (long?)null,
                procs = Want("procs") && GetPerformanceInfo(out var pi, (uint)Marshal.SizeOf<PerformanceInformation>()) ? (int)pi.ProcessCount : (int?)null,
            };
            foreach (var (w, want) in wants.ToArray())
                if (want.SystemMs > 0) w.Push(new { type = "widgetData", system = lastSystem });
        }
        catch (Exception ex) { Log.Error("System widget sample", ex); }
    }

    /// <summary>"pid_12_luid_0x0_0x1234_phys_0_eng_3_engtype_3D" → the part after a key, n pieces long.</summary>
    private static string Part(string name, string key, int pieces)
    {
        int i = name.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return "";
        var rest = name[(i + key.Length)..].Split('_');
        return string.Join("_", rest.Take(pieces));
    }

    /// <summary>"NVIDIA GeForce RTX 3060 Laptop GPU" → "GeForce RTX 3060 Laptop"; "AMD Radeon(TM) Graphics" → "Radeon Graphics".</summary>
    private static string ShortGpuName(string name)
    {
        foreach (var noise in new[] { "(TM)", "(R)", "(tm)", "(r)", "NVIDIA ", "AMD ", "Intel(R) ", " GPU" })
            name = name.Replace(noise, "");
        return System.Text.RegularExpressions.Regex.Replace(name, @"\s+", " ").Trim();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetPerformanceInfo(out PerformanceInformation info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    // ---- media -------------------------------------------------------------------------------

    private GlobalSystemMediaTransportControlsSessionManager? manager;
    private GlobalSystemMediaTransportControlsSession? session;
    private object? lastMedia;
    private bool mediaStarting;
    private int mediaVersion;

    private void ApplyMedia()
    {
        bool needed = wants.Values.Any(w => w.Media);
        if (needed && manager == null && !mediaStarting) _ = StartMedia();
        else if (!needed && manager != null) StopMedia();
    }

    private async Task StartMedia()
    {
        mediaStarting = true;
        try
        {
            var m = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            ui.Post(_ =>
            {
                mediaStarting = false;
                if (!wants.Values.Any(w => w.Media)) return; // nobody wants it any more
                manager = m;
                manager.CurrentSessionChanged += OnSessionChanged;
                Watch(manager.GetCurrentSession());
            }, null);
        }
        catch (Exception ex)
        {
            mediaStarting = false;
            Log.Error("Media sessions", ex);
        }
    }

    private void StopMedia()
    {
        if (manager != null) manager.CurrentSessionChanged -= OnSessionChanged;
        Watch(null);
        manager = null;
        lastMedia = null;
        ApplyLevel();
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) =>
        ui.Post(_ => { if (manager != null) Watch(manager.GetCurrentSession()); }, null);

    private void Watch(GlobalSystemMediaTransportControlsSession? next)
    {
        if (session != null)
        {
            session.MediaPropertiesChanged -= OnMediaChanged;
            session.PlaybackInfoChanged -= OnPlaybackChanged;
            session.TimelinePropertiesChanged -= OnTimelineChanged;
        }
        session = next;
        if (session != null)
        {
            session.MediaPropertiesChanged += OnMediaChanged;
            session.PlaybackInfoChanged += OnPlaybackChanged;
            session.TimelinePropertiesChanged += OnTimelineChanged;
        }
        _ = PublishMedia(withPicture: true);
    }

    private void OnMediaChanged(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs a) =>
        ui.Post(_ => _ = PublishMedia(withPicture: true), null);

    private void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs a) =>
        ui.Post(_ => _ = PublishMedia(withPicture: false), null);

    private void OnTimelineChanged(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs a) =>
        ui.Post(_ => _ = PublishMedia(withPicture: false), null);

    // The cover belongs to a track: kept while the same track plays, fetched again when it changes,
    // and asked for again a few times when the player publishes the track before its picture.
    private string? coverTrack, coverUrl, coverColor;
    private int coverTries;
    private System.Windows.Forms.Timer? coverRetry;

    private async Task PublishMedia(bool withPicture)
    {
        int version = ++mediaVersion;
        var s = session;
        object? data = null;
        try
        {
            if (s != null)
            {
                var props = await s.TryGetMediaPropertiesAsync();
                var info = s.GetPlaybackInfo();
                string app = AppName(s.SourceAppUserModelId ?? "");
                string title = props?.Title ?? "", artist = props?.Artist is { Length: > 0 } a ? a : props?.AlbumArtist ?? "";
                string track = $"{s.SourceAppUserModelId}|{title}|{artist}|{props?.AlbumTitle}";
                if (track != coverTrack)
                {
                    coverTrack = track;
                    coverUrl = coverColor = null;
                    coverTries = 0;
                    withPicture = true;
                }
                if ((withPicture || coverUrl == null) && props?.Thumbnail != null)
                {
                    var cover = await Cover(props.Thumbnail);
                    if (version != mediaVersion && track != coverTrack) return;
                    if (cover.Url != null) (coverUrl, coverColor) = cover;
                }
                if (coverUrl == null && coverTries < 5) RetryCover(++coverTries);

                var timeline = s.GetTimelineProperties();
                double duration = timeline == null ? 0 : (timeline.EndTime - timeline.StartTime).TotalSeconds;
                double position = timeline == null ? 0 : (timeline.Position - timeline.StartTime).TotalSeconds;
                var playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                data = new
                {
                    title,
                    artist,
                    app,
                    playing,
                    canPrevious = info?.Controls.IsPreviousEnabled ?? false,
                    canNext = info?.Controls.IsNextEnabled ?? false,
                    canPlayPause = info?.Controls.IsPlayPauseToggleEnabled ?? false,
                    picture = coverUrl,
                    color = coverColor,
                    // The page moves the position on by itself while playing, from when it was measured.
                    duration = duration > 1 && duration < 86400 ? Math.Round(duration, 2) : 0,
                    position = Math.Round(Math.Max(0, position), 2),
                    measured = timeline?.LastUpdatedTime.ToUnixTimeMilliseconds() ?? 0,
                    rate = info?.PlaybackRate ?? 1,
                    // The playing program's own volume in the mixer (null: it has no sound session now).
                    volume = AppVolume.Get(s.SourceAppUserModelId ?? "") is float v ? Math.Round(v, 3) : (double?)null,
                };
            }
            else coverTrack = null;
        }
        catch (Exception ex) { Log.Info($"Media info: {ex.Message}"); }
        if (version != mediaVersion) return; // a newer change is on its way
        lastMedia = data;
        ApplyLevel();
        foreach (var (w, want) in wants.ToArray())
            if (want.Media) w.Push(new { type = "widgetData", media = data });
    }

    private void RetryCover(int attempt)
    {
        coverRetry ??= new System.Windows.Forms.Timer();
        coverRetry.Stop();
        coverRetry.Interval = 400 * attempt;
        coverRetry.Tick -= OnCoverRetry;
        coverRetry.Tick += OnCoverRetry;
        coverRetry.Start();
    }

    private void OnCoverRetry(object? sender, EventArgs e)
    {
        coverRetry?.Stop();
        if (session != null && manager != null) _ = PublishMedia(withPicture: true);
    }

    /// <summary>
    /// Any picture a player gives (JPEG, PNG, WebP, GIF, BMP; any size): decoded with the Windows
    /// imaging codecs, black letterbox bars trimmed (video thumbnails), scaled to at most 384 px and
    /// sent as a small JPEG data: URL, with the picture's main colour for the page's glow.
    /// </summary>
    private static async Task<(string? Url, string? Color)> Cover(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        byte[] raw;
        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 16_000_000) return (null, null);
            using var input = stream.AsStreamForRead();
            using var copy = new MemoryStream();
            await input.CopyToAsync(copy);
            raw = copy.ToArray();
        }
        catch (Exception ex) { Log.Info($"Cover read: {ex.Message}"); return (null, null); }
        if (raw.Length == 0) return (null, null);
        try
        {
            using var source = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await source.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(raw));
            source.Seek(0);
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(source);
            uint w = decoder.OrientedPixelWidth, h = decoder.OrientedPixelHeight;
            if (w == 0 || h == 0) return (null, null);

            // A small copy to find letterbox bars and the main colour.
            const uint probe = 64;
            double k = Math.Min(1.0, (double)probe / Math.Max(w, h));
            uint pw = Math.Max(1, (uint)Math.Round(w * k)), ph = Math.Max(1, (uint)Math.Round(h * k));
            var small = await decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = pw, ScaledHeight = ph, InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant },
                Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.ColorManageToSRgb);
            var px = small.DetachPixelData();
            var (left, top, right, bottom) = Letterbox(px, (int)pw, (int)ph);
            string color = MainColour(px, (int)pw, left, top, right, bottom);

            // The picture itself: the part inside the bars, at most 384 px on its long side.
            double cx = (double)left / pw, cy = (double)top / ph, cw = (double)(right - left) / pw, chh = (double)(bottom - top) / ph;
            double scale = Math.Min(1.0, 384.0 / Math.Max(w * cw, h * chh));
            uint sw = Math.Max(1, (uint)Math.Round(w * scale)), sh = Math.Max(1, (uint)Math.Round(h * scale));
            var bounds = new Windows.Graphics.Imaging.BitmapBounds
            {
                X = (uint)Math.Round(sw * cx), Y = (uint)Math.Round(sh * cy),
                Width = Math.Max(1, (uint)Math.Round(sw * cw)), Height = Math.Max(1, (uint)Math.Round(sh * chh)),
            };
            bounds.Width = Math.Min(bounds.Width, sw - bounds.X);
            bounds.Height = Math.Min(bounds.Height, sh - bounds.Y);
            var full = await decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = sw, ScaledHeight = sh, Bounds = bounds, InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant },
                Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.ColorManageToSRgb);

            using var output = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var options = new Windows.Graphics.Imaging.BitmapPropertySet
            {
                ["ImageQuality"] = new Windows.Graphics.Imaging.BitmapTypedValue(0.88, Windows.Foundation.PropertyType.Single),
            };
            var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId, output, options);
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                bounds.Width, bounds.Height, 96, 96, full.DetachPixelData());
            await encoder.FlushAsync();
            var jpeg = new byte[output.Size];
            output.Seek(0);
            using (var reader = new Windows.Storage.Streams.DataReader(output))
            {
                await reader.LoadAsync((uint)output.Size);
                reader.ReadBytes(jpeg);
            }
            return ($"data:image/jpeg;base64,{Convert.ToBase64String(jpeg)}", color);
        }
        catch (Exception ex)
        {
            // A format Windows can't decode: send it as it is when the browser may know it.
            Log.Info($"Cover decode: {ex.Message}");
            string? type = raw.Length > 3 && raw[0] == 0xFF && raw[1] == 0xD8 ? "image/jpeg"
                : raw.Length > 3 && raw[0] == 0x89 && raw[1] == 0x50 ? "image/png"
                : raw.Length > 12 && raw[8] == 'W' && raw[9] == 'E' && raw[10] == 'B' ? "image/webp"
                : raw.Length > 3 && raw[0] == 'G' && raw[1] == 'I' ? "image/gif" : null;
            return type != null && raw.Length <= 1_500_000 ? ($"data:{type};base64,{Convert.ToBase64String(raw)}", null) : (null, null);
        }
    }

    /// <summary>Rows and columns at the edges that are (nearly) black and even: the bars around a video frame.</summary>
    private static (int Left, int Top, int Right, int Bottom) Letterbox(byte[] px, int w, int h)
    {
        bool Dark(int x, int y) { int i = (y * w + x) * 4; return px[i] < 24 && px[i + 1] < 24 && px[i + 2] < 24; }
        bool RowDark(int y) { int n = 0; for (int x = 0; x < w; x++) if (Dark(x, y)) n++; return n >= w * 0.97; }
        bool ColDark(int x) { int n = 0; for (int y = 0; y < h; y++) if (Dark(x, y)) n++; return n >= h * 0.97; }
        int top = 0, bottom = h, left = 0, right = w;
        while (top < h / 3 && RowDark(top)) top++;
        while (bottom > h - h / 3 && RowDark(bottom - 1)) bottom--;
        while (left < w / 3 && ColDark(left)) left++;
        while (right > w - w / 3 && ColDark(right - 1)) right--;
        // Only trim real bars: a few rows at least, about as thick on both sides (a letterbox is
        // centred), so the dark edge of a dark cover is left alone.
        static bool Bars(int a, int b, int size) => a >= 2 && b >= 2 && Math.Abs(a - b) <= 1 + size / 20;
        if (!Bars(top, h - bottom, h)) { top = 0; bottom = h; }
        if (!Bars(left, w - right, w)) { left = 0; right = w; }
        return (left, top, right, bottom);
    }

    /// <summary>The picture's most telling colour: the average of its colourful pixels, lifted when too dark.</summary>
    private static string MainColour(byte[] px, int w, int left, int top, int right, int bottom)
    {
        double r = 0, g = 0, b = 0, weight = 0;
        for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
            {
                int i = (y * w + x) * 4;
                double B = px[i], G = px[i + 1], R = px[i + 2];
                double max = Math.Max(R, Math.Max(G, B)), min = Math.Min(R, Math.Min(G, B));
                double wt = 0.05 + (max - min) / 255.0 * (max / 255.0); // saturated and bright count most
                r += R * wt; g += G * wt; b += B * wt; weight += wt;
            }
        if (weight <= 0) return "#5b6b8c";
        r /= weight; g /= weight; b /= weight;
        double peak = Math.Max(r, Math.Max(g, b));
        if (peak < 140 && peak > 0) { double lift = 140 / peak; r *= lift; g *= lift; b *= lift; }
        return $"#{(int)Math.Min(255, r):x2}{(int)Math.Min(255, g):x2}{(int)Math.Min(255, b):x2}";
    }

    /// <summary>
    /// A readable name for the player: the Store app's display name, else the exe's description,
    /// else the id tidied ("com.squirrel.youtube_music_desktop_app" → "Youtube music").
    /// </summary>
    private static string AppName(string id)
    {
        if (id.Length == 0) return "";
        if (AppNames.TryGetValue(id, out var known)) return known;
        string name = "";
        try { name = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(id)?.DisplayInfo?.DisplayName ?? ""; } catch { }
        if (name.Length == 0)
            try
            {
                var running = System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(id));
                if (running.Length > 0) name = running[0].MainModule?.FileVersionInfo.FileDescription ?? "";
                foreach (var p in running) p.Dispose();
            }
            catch { }
        if (name.Length == 0)
        {
            string last = Path.GetFileNameWithoutExtension(id.Split('!')[0]);
            last = last.Contains('.') && !last.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? last[(last.LastIndexOf('.') + 1)..] : last;
            foreach (var tail in new[] { "_desktop_app", "_desktop", "_app" })
                if (last.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) { last = last[..^tail.Length]; break; }
            last = last.Replace('_', ' ').Replace('-', ' ').Trim();
            name = last.Length > 0 ? char.ToUpper(last[0]) + last[1..] : id;
        }
        AppNames[id] = name;
        return name;
    }

    private static readonly Dictionary<string, string> AppNames = new(StringComparer.OrdinalIgnoreCase);

    public async void Control(string action)
    {
        var s = session;
        if (s == null) return;
        try
        {
            _ = action switch
            {
                "playPause" => await s.TryTogglePlayPauseAsync(),
                "next" => await s.TrySkipNextAsync(),
                "previous" => await s.TrySkipPreviousAsync(),
                _ => false,
            };
        }
        catch (Exception ex) { Log.Info($"Media control: {ex.Message}"); }
    }

    /// <summary>The now-playing slider: sets the playing program's own volume, not the system's.</summary>
    public void SetVolume(double level)
    {
        var s = session;
        if (s == null || double.IsNaN(level)) return;
        AppVolume.Set(s.SourceAppUserModelId ?? "", (float)level);
    }

    public void Dispose()
    {
        timer.Dispose();
        levelTimer.Dispose();
        audio.Dispose();
        coverRetry?.Dispose();
        perf?.Dispose();
        StopMedia();
        wants.Clear();
    }
}
