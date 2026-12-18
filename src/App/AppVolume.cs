using System.Diagnostics;
using System.Runtime.InteropServices;
using Prostir.Core;

namespace Prostir.App;

/// <summary>
/// The volume of one program in the Windows volume mixer (its audio sessions on the default output
/// device), found from the media session's app id: what the now-playing widget's slider changes.
/// Only that program gets louder or quieter; the system volume stays as it is.
/// </summary>
internal static class AppVolume
{
    /// <summary>The program's volume, 0..1, or null when it has no sound session now.</summary>
    public static float? Get(string appId)
    {
        float? found = null;
        Each(appId, v => { if (v.GetMasterVolume(out float level) == 0) found = Math.Max(found ?? 0, level); });
        return found;
    }

    /// <summary>Sets the program's volume (every session it has); false when it has none.</summary>
    public static bool Set(string appId, float level)
    {
        level = Math.Clamp(level, 0, 1);
        bool any = false;
        var context = Guid.Empty;
        Each(appId, v => { if (v.SetMasterVolume(level, ref context) == 0) any = true; });
        return any;
    }

    private static void Each(string appId, Action<ISimpleAudioVolume> action)
    {
        if (string.IsNullOrWhiteSpace(appId)) return;
        object? enumerator = null, device = null, manager = null, sessions = null;
        try
        {
            enumerator = new MMDeviceEnumerator();
            if (((IMMDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var dev) != 0 || dev == null) return;
            device = dev;
            var iid = typeof(IAudioSessionManager2).GUID;
            if (dev.Activate(ref iid, 0x17 /* CLSCTX_ALL */, IntPtr.Zero, out manager) != 0 || manager is not IAudioSessionManager2 m) return;
            if (m.GetSessionEnumerator(out var list) != 0 || list == null) return;
            sessions = list;
            list.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (list.GetSession(i, out var control) != 0 || control == null) continue;
                try
                {
                    if (control is not IAudioSessionControl2 c2) continue;
                    if (c2.GetState(out int state) == 0 && state == 2 /* expired */) continue;
                    if (!Matches(appId, c2)) continue;
                    if (control is ISimpleAudioVolume volume) action(volume);
                }
                catch { }
                finally { Marshal.ReleaseComObject(control); }
            }
        }
        catch (Exception ex) { Log.Info($"App volume: {ex.Message}"); }
        finally
        {
            foreach (var o in new[] { sessions, manager, device, enumerator })
                if (o != null) try { Marshal.ReleaseComObject(o); } catch { }
        }
    }

    /// <summary>
    /// Whether a sound session belongs to the media app: its id names the session (packaged apps),
    /// or the app id and the session's program name share a name ("Spotify.exe", "MSEdge", "Chrome").
    /// </summary>
    private static bool Matches(string appId, IAudioSessionControl2 c)
    {
        string id = appId.Trim();
        string key = id.Split('!')[0];
        if (key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) key = key[..^4];
        key = key.Split('\\', '/')[^1];
        string? process = null;
        if (c.GetProcessId(out uint pid) == 0 && pid != 0)
        {
            // Never Prostir+ itself (its pages may play sound).
            if (pid == (uint)Environment.ProcessId) return false;
            try { using var p = Process.GetProcessById((int)pid); process = p.ProcessName; } catch { }
        }
        // The WebView2 runtime is shared by many programs (Teams, Outlook, Prostir+); "MSEdge"
        // must not reach it through the name.
        if (process != null && process.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)
            && !key.Equals(process, StringComparison.OrdinalIgnoreCase)) return false;
        // A packaged app's id ("Publisher.App_hash!App") names its sessions exactly.
        if (id.Contains('!') && c.GetSessionInstanceIdentifier(out var instPtr) == 0 && instPtr != IntPtr.Zero)
        {
            string instance = Marshal.PtrToStringUni(instPtr) ?? "";
            Marshal.FreeCoTaskMem(instPtr);
            if (instance.Contains(id.Split('!')[0], StringComparison.OrdinalIgnoreCase)) return true;
        }
        if (process == null) return false;
        if (key.Equals(process, StringComparison.OrdinalIgnoreCase)) return true;
        return process.Length >= 4 && key.Contains(process, StringComparison.OrdinalIgnoreCase);
    }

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

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(IntPtr group, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
    }
}
