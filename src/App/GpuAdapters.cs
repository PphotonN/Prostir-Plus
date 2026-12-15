using System.Runtime.InteropServices;

namespace Prostir.App;

/// <summary>
/// The graphics adapters in this PC (DXGI): name, dedicated video memory and the LUID the
/// performance counters use in their instance names ("luid_0x00000000_0x0000D1B5"). Software
/// adapters (Microsoft Basic Render Driver) are left out.
/// </summary>
internal static class GpuAdapters
{
    public sealed record Adapter(string Name, long Memory, string Luid);

    public static List<Adapter> List()
    {
        var list = new List<Adapter>();
        try
        {
            var iid = typeof(IDXGIFactory1).GUID;
            if (CreateDXGIFactory1(ref iid, out var factoryObj) != 0 || factoryObj is not IDXGIFactory1 factory) return list;
            try
            {
                for (uint i = 0; i < 16; i++)
                {
                    if (factory.EnumAdapters1(i, out var adapter) != 0 || adapter == null) break;
                    try
                    {
                        if (adapter.GetDesc1(out var desc) != 0) continue;
                        if ((desc.Flags & 2) != 0) continue; // DXGI_ADAPTER_FLAG_SOFTWARE
                        string luid = $"0x{desc.LuidHigh:X8}_0x{desc.LuidLow:X8}";
                        if (list.Any(a => a.Luid == luid)) continue;
                        list.Add(new Adapter(desc.Description.TrimEnd('\0').Trim(), (long)desc.DedicatedVideoMemory, luid));
                    }
                    finally { Marshal.ReleaseComObject(adapter); }
                }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }
        catch (Exception ex) { Core.Log.Info($"Graphics adapters: {ex.Message}"); }
        return list;
    }

    /// <summary>
    /// The adapter Windows rates as using the least power (the integrated one on a laptop with two),
    /// as Chromium's "--use-adapter-luid" wants it; null when there is only one adapter to choose from.
    /// </summary>
    public static (string Name, string Switch)? PowerSaving()
    {
        if (List().Count < 2) return null;
        try
        {
            var iid = typeof(IDXGIFactory6).GUID;
            if (CreateDXGIFactory1(ref iid, out var obj) != 0 || obj is not IDXGIFactory6 factory) return null;
            try
            {
                var aiid = typeof(IDXGIAdapter1).GUID;
                for (uint i = 0; i < 8; i++)
                {
                    if (factory.EnumAdapterByGpuPreference(i, 1 /* minimum power */, ref aiid, out var a) != 0 || a is not IDXGIAdapter1 adapter) return null;
                    try
                    {
                        if (adapter.GetDesc1(out var desc) != 0 || (desc.Flags & 2) != 0) continue;
                        return (desc.Description.TrimEnd('\0').Trim(), $"{desc.LuidHigh},{desc.LuidLow}");
                    }
                    finally { Marshal.ReleaseComObject(adapter); }
                }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }
        catch (Exception ex) { Core.Log.Info($"Power-saving adapter: {ex.Message}"); }
        return null;
    }

    [ComImport, Guid("c1b6694f-ff09-44a9-b03c-77900a0a1d17"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory6
    {
        // IDXGIObject (4), IDXGIFactory (5), IDXGIFactory1 (2), IDXGIFactory2 (11), IDXGIFactory3 (1), IDXGIFactory4 (2), IDXGIFactory5 (1)
        void M0(); void M1(); void M2(); void M3();
        void M4(); void M5(); void M6(); void M7(); void M8();
        void M9(); void M10();
        void M11(); void M12(); void M13(); void M14(); void M15(); void M16(); void M17(); void M18(); void M19(); void M20(); void M21();
        void M22();
        void M23(); void M24();
        void M25();
        [PreserveSig] int EnumAdapterByGpuPreference(uint index, int preference, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object adapter);
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        // IDXGIObject
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        // IDXGIFactory
        void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
        // IDXGIFactory1
        [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        // IDXGIObject
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        // IDXGIAdapter
        void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
        // IDXGIAdapter1
        [PreserveSig] int GetDesc1(out AdapterDesc1 desc);
    }
}
