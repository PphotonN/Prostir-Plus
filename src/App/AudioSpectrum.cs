using System.Runtime.InteropServices;
using Prostir.Core;

namespace Prostir.App;

/// <summary>
/// The spectrum of the sound the PC is playing right now, for scenes that move with the music
/// ("audio": true in scene.json). It listens to the default output device the way Windows' own
/// loopback does (WASAPI loopback, shared mode, no rights needed), keeps only the last ~43 ms of
/// samples in memory, and turns them into 64 band levels (40 Hz to 16 kHz, log-spaced, 0..255).
/// Nothing is recorded or stored, and nothing but those 64 numbers leaves this class. It runs only
/// while a visible, moving scene asks for it.
/// </summary>
internal static class CoreAudio
{
    private static readonly Type? EnumeratorType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));

    /// <summary>
    /// The Windows audio device enumerator, as a plain COM object. Each user casts it to its own
    /// interface declaration. A ComImport class per file does not work: Windows hands out the same
    /// enumerator object, the runtime keeps one wrapper for it, and the second file's class cast fails.
    /// </summary>
    public static object NewEnumerator() =>
        Activator.CreateInstance(EnumeratorType ?? throw new COMException("no audio device enumerator"))!;
}

internal sealed class AudioSpectrum : IDisposable
{
    public const int Bands = 64;
    private const int FftSize = 2048;

    private readonly object gate = new();
    private readonly float[] ring = new float[FftSize];
    private int ringPos;
    private readonly float[] levels = new float[Bands];
    private float peakTrack = 0.02f; // slow automatic gain: quiet music still draws
    private Thread? thread;
    private volatile bool running;
    private int sampleRate = 48000;
    private DateTime lastSound = DateTime.MinValue;

    public bool Running => running;

    public void Start()
    {
        if (running) return;
        running = true;
        thread = new Thread(Loop) { IsBackground = true, Name = "Prostir audio spectrum", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    public void Stop()
    {
        running = false;
        thread?.Join(1000);
        thread = null;
        lock (gate) { Array.Clear(levels); Array.Clear(ring); }
    }

    public void Dispose() => Stop();

    /// <summary>The 64 band levels, 0..255; falls to silence on its own when nothing plays.</summary>
    public byte[] Read()
    {
        var bands = new float[Bands];
        float[] window = new float[FftSize];
        lock (gate)
        {
            for (int i = 0; i < FftSize; i++) window[i] = ring[(ringPos + i) % FftSize];
        }
        bool silent = (DateTime.UtcNow - lastSound).TotalMilliseconds > 250;
        if (!silent) Analyse(window, bands);
        var result = new byte[Bands];
        lock (gate)
        {
            for (int b = 0; b < Bands; b++)
            {
                float target = silent ? 0 : bands[b];
                // Fast attack, slower fall: lines jump with a beat and settle smoothly.
                levels[b] += (target - levels[b]) * (target > levels[b] ? 0.6f : 0.25f);
                result[b] = (byte)Math.Clamp((int)MathF.Round(levels[b] * 255), 0, 255);
            }
        }
        return result;
    }

    private void Analyse(float[] samples, float[] bands)
    {
        var re = new float[FftSize];
        var im = new float[FftSize];
        for (int i = 0; i < FftSize; i++)
            re[i] = samples[i] * (0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (FftSize - 1))); // Hann window
        Fft(re, im);
        float binHz = (float)sampleRate / FftSize;
        float lo = 40, hi = MathF.Min(16000, sampleRate / 2f - binHz);
        float max = 0;
        for (int b = 0; b < Bands; b++)
        {
            float f0 = lo * MathF.Pow(hi / lo, (float)b / Bands), f1 = lo * MathF.Pow(hi / lo, (float)(b + 1) / Bands);
            int k0 = Math.Max(1, (int)(f0 / binHz)), k1 = Math.Max(k0 + 1, (int)MathF.Ceiling(f1 / binHz));
            float sum = 0;
            for (int k = k0; k < k1 && k < FftSize / 2; k++) sum = MathF.Max(sum, MathF.Sqrt(re[k] * re[k] + im[k] * im[k]));
            // Higher bands carry less energy in music: a gentle tilt keeps the whole width alive.
            bands[b] = sum * (1 + b / 24f);
            max = MathF.Max(max, bands[b]);
        }
        peakTrack = MathF.Max(max, peakTrack * 0.995f + max * 0.005f);
        peakTrack = MathF.Max(peakTrack, 0.02f);
        for (int b = 0; b < Bands; b++)
        {
            float v = bands[b] / peakTrack;
            bands[b] = MathF.Pow(Math.Clamp(v, 0, 1), 0.7f); // a little compression, like a meter
        }
    }

    private static void Fft(float[] re, float[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            float angle = -2 * MathF.PI / len;
            float wr = MathF.Cos(angle), wi = MathF.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                float cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    float tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                }
            }
        }
    }

    // ---- capture --------------------------------------------------------------------------------

    private void Loop()
    {
        while (running)
        {
            try { Capture(); }
            catch (Exception ex) { Log.Info($"Audio spectrum: {ex.Message}"); }
            // Device gone or changed (headphones, another default device): try again shortly.
            for (int i = 0; i < 20 && running; i++) Thread.Sleep(100);
        }
    }

    private void Capture()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        IntPtr format = IntPtr.Zero;
        try
        {
            enumerator = (IMMDeviceEnumerator)CoreAudio.NewEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out device) != 0 || device == null) return;
            device.GetId(out string deviceId);
            var iid = typeof(IAudioClient).GUID;
            Check(device.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out object obj));
            client = (IAudioClient)obj;
            Check(client.GetMixFormat(out format));
            var wf = Marshal.PtrToStructure<WAVEFORMATEX>(format);
            sampleRate = (int)wf.nSamplesPerSec;
            int channels = Math.Max(1, (int)wf.nChannels);
            bool isFloat = wf.wFormatTag == 3 /* IEEE float */ ||
                (wf.wFormatTag == 0xFFFE && wf.cbSize >= 22 && Marshal.PtrToStructure<Guid>(format + 24) == new Guid("00000003-0000-0010-8000-00aa00389b71"));
            int bits = wf.wBitsPerSample;
            if (!(isFloat && bits == 32) && bits != 16) throw new NotSupportedException($"sample format {wf.wFormatTag}/{bits} bit");

            Check(client.Initialize(0 /* shared */, 0x00020000 /* AUDCLNT_STREAMFLAGS_LOOPBACK */, 2_000_000 /* 200 ms */, 0, format, IntPtr.Zero));
            var captureIid = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref captureIid, out object cap));
            capture = (IAudioCaptureClient)cap;
            Check(client.Start());

            var checkedAt = DateTime.UtcNow;
            while (running)
            {
                Thread.Sleep(10);
                while (true)
                {
                    Check(capture.GetNextPacketSize(out uint packet));
                    if (packet == 0) break;
                    Check(capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _));
                    bool silentPacket = (flags & 0x2) != 0;
                    lock (gate)
                    {
                        for (int f = 0; f < frames; f++)
                        {
                            float sum = 0;
                            if (!silentPacket)
                                for (int c = 0; c < channels; c++)
                                    sum += isFloat
                                        ? BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, (f * channels + c) * 4))
                                        : Marshal.ReadInt16(data, (f * channels + c) * 2) / 32768f;
                            ring[ringPos] = sum / channels;
                            ringPos = (ringPos + 1) % FftSize;
                        }
                    }
                    if (!silentPacket && frames > 0) lastSound = DateTime.UtcNow;
                    capture.ReleaseBuffer(frames);
                }
                // Follow the default device (headphones plugged in, another output picked).
                if ((DateTime.UtcNow - checkedAt).TotalSeconds > 3)
                {
                    checkedAt = DateTime.UtcNow;
                    if (enumerator.GetDefaultAudioEndpoint(0, 1, out var now) == 0 && now != null)
                    {
                        now.GetId(out string id);
                        Marshal.ReleaseComObject(now);
                        if (id != deviceId) return;
                    }
                }
            }
        }
        finally
        {
            try { client?.Stop(); } catch { }
            if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
            foreach (var o in new object?[] { capture, client, device, enumerator })
                if (o != null) try { Marshal.ReleaseComObject(o); } catch { }
        }
    }

    private static void Check(int hr)
    {
        if (hr < 0) throw new COMException($"0x{hr:x8}", hr);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
