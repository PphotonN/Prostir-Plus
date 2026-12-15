using System.Runtime.InteropServices;

namespace Prostir.App;

/// <summary>
/// How loud the sound playing right now is (the default output device's peak meter, left and
/// right), for the now-playing widget's equalizer. Reading the meter is cheap and records nothing;
/// it runs only while a visible widget with an equalizer asks for it.
/// </summary>
internal sealed class AudioLevel : IDisposable
{
    private IAudioMeterInformation? meter;
    private DateTime acquiredAt;

    /// <summary>(peak, left, right), 0..1; zeros when there is no output device.</summary>
    public (float Peak, float Left, float Right) Read()
    {
        try
        {
            // The default device can change (headphones plugged in): look again every few seconds.
            if (meter == null || (DateTime.UtcNow - acquiredAt).TotalSeconds > 4) Acquire();
            if (meter == null) return (0, 0, 0);
            meter.GetPeakValue(out float peak);
            meter.GetMeteringChannelCount(out int channels);
            if (channels >= 2)
            {
                var values = new float[channels];
                meter.GetChannelsPeakValues(channels, values);
                return (peak, values[0], values[1]);
            }
            return (peak, peak, peak);
        }
        catch
        {
            Release();
            return (0, 0, 0);
        }
    }

    private void Acquire()
    {
        Release();
        acquiredAt = DateTime.UtcNow;
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            try
            {
                if (enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var device) != 0 || device == null) return;
                try
                {
                    var iid = typeof(IAudioMeterInformation).GUID;
                    if (device.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out var obj) == 0)
                        meter = obj as IAudioMeterInformation;
                }
                finally { Marshal.ReleaseComObject(device); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch { meter = null; }
    }

    private void Release()
    {
        if (meter != null) { try { Marshal.ReleaseComObject(meter); } catch { } }
        meter = null;
    }

    public void Dispose() => Release();

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
        [PreserveSig] int GetMeteringChannelCount(out int count);
        [PreserveSig] int GetChannelsPeakValues(int count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] peaks);
    }
}
