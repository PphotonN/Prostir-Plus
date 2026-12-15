using System.Runtime.InteropServices;

namespace Prostir.App;

/// <summary>
/// A small wrapper over the Windows performance counters (PDH), used by the system widget for what
/// plain APIs don't give: per-core load, CPU speed, GPU load and memory, disk activity, process count.
/// Counter paths are the English names, so they work in any Windows language. Rates need two
/// samples: the first <see cref="Collect"/> after adding counters returns nothing for them.
/// </summary>
internal sealed class PerfCounters : IDisposable
{
    private IntPtr query;
    public int LastError { get; private set; }
    private readonly Dictionary<string, IntPtr> counters = new();

    public PerfCounters()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) query = IntPtr.Zero;
    }

    public bool Add(string path)
    {
        if (query == IntPtr.Zero || counters.ContainsKey(path)) return counters.ContainsKey(path);
        int status = PdhAddEnglishCounterW(query, path, IntPtr.Zero, out var counter);
        if (status != 0) { LastError = status; return false; }
        counters[path] = counter;
        return true;
    }

    public void Collect()
    {
        if (query != IntPtr.Zero && counters.Count > 0) PdhCollectQueryData(query);
    }

    /// <summary>One value, or null when it is not available (yet).</summary>
    public double? Value(string path)
    {
        if (!counters.TryGetValue(path, out var counter)) return null;
        int status = PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var value);
        if (status != 0 || value.CStatus > 1)
        {
            if (Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") == "1") Core.Log.Info($"Counter {path}: status 0x{status:x8}, value status 0x{value.CStatus:x8}");
            return null;
        }
        return value.Double;
    }

    /// <summary>Every instance of a wildcard counter ("\GPU Engine(*)\Utilization Percentage").</summary>
    public List<(string Name, double Value)> Values(string path)
    {
        var list = new List<(string, double)>();
        if (!counters.TryGetValue(path, out var counter)) return list;
        uint size = 0, count = 0;
        int status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, ref count, IntPtr.Zero);
        if (status != PDH_MORE_DATA || size == 0) return list;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, ref count, buffer) != 0) return list;
            int stride = Marshal.SizeOf<ItemW>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<ItemW>(buffer + i * stride);
                if (item.Value.CStatus > 1) continue;
                list.Add((Marshal.PtrToStringUni(item.Name) ?? "", item.Value.Double));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return list;
    }

    public void Dispose()
    {
        if (query != IntPtr.Zero) PdhCloseQuery(query);
        query = IntPtr.Zero;
        counters.Clear();
    }

    private const uint PDH_FMT_DOUBLE = 0x00000200, PDH_FMT_NOCAP100 = 0x00008000;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Explicit)]
    private struct FmtValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double Double;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ItemW
    {
        public IntPtr Name;
        public FmtValue Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FmtValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
}
