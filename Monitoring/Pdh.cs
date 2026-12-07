using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GpuClocksmith.Monitoring
{
    /// <summary>
    /// Windows performance counters through PDH, the API Task Manager and perfmon use.
    ///
    /// .NET's PerformanceCounter / PerformanceCounterCategory.ReadCategory re-read the whole counter object
    /// (every counter of every instance, through the registry's performance data) on each NextValue or
    /// ReadCategory call, so reading a handful of values cost several full reads of large objects every
    /// second. A PDH query reads each object once per CollectQueryData, computes rates itself, and keeps its
    /// handles open between reads.
    /// </summary>
    internal sealed class PdhQuery : IDisposable
    {
        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const uint PDH_FMT_NOCAP100 = 0x00008000;
        private const uint PDH_MORE_DATA = 0x800007D2;
        private const uint PDH_CSTATUS_VALID_DATA = 0x0;
        private const uint PDH_CSTATUS_NEW_DATA = 0x1;

        [StructLayout(LayoutKind.Explicit)]
        private struct PDH_FMT_COUNTERVALUE
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(8)] public double DoubleValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);

        private IntPtr query;
        private readonly Dictionary<string, IntPtr> counters = new Dictionary<string, IntPtr>();
        private IntPtr arrayBuffer;
        private uint arrayBufferSize;

        public bool Ok => query != IntPtr.Zero;

        public PdhQuery()
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) query = IntPtr.Zero;
        }

        /// <summary>Adds a counter by its English path (works on any Windows language). False if it doesn't exist.</summary>
        public bool Add(string key, string path)
        {
            if (query == IntPtr.Zero) return false;
            if (PdhAddEnglishCounterW(query, path, IntPtr.Zero, out var c) != 0) return false;
            counters[key] = c;
            return true;
        }

        public bool Has(string key) => counters.ContainsKey(key);

        /// <summary>Takes one reading of every counter. Rates need two readings, so the first gives no rates.</summary>
        public bool Collect() => query != IntPtr.Zero && PdhCollectQueryData(query) == 0;

        public double? Value(string key)
        {
            if (!counters.TryGetValue(key, out var c)) return null;
            if (PdhGetFormattedCounterValue(c, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var v) != 0) return null;
            if (v.CStatus != PDH_CSTATUS_VALID_DATA && v.CStatus != PDH_CSTATUS_NEW_DATA) return null;
            return double.IsNaN(v.DoubleValue) || double.IsInfinity(v.DoubleValue) ? null : v.DoubleValue;
        }

        /// <summary>
        /// Every instance of a wildcard counter (e.g. \Processor Information(*)\% Processor Utility), as
        /// name/value pairs. The buffer is kept between calls, so steady reads allocate only the names.
        /// </summary>
        public void Each(string key, Action<string, double> visit)
        {
            if (!counters.TryGetValue(key, out var c)) return;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint size = arrayBufferSize;
                uint status = PdhGetFormattedCounterArrayW(c, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, arrayBuffer);
                if (status == PDH_MORE_DATA)
                {
                    if (arrayBuffer != IntPtr.Zero) Marshal.FreeHGlobal(arrayBuffer);
                    arrayBufferSize = size + 4096;
                    arrayBuffer = Marshal.AllocHGlobal((int)arrayBufferSize);
                    continue;
                }
                if (status != 0) return;

                // PDH_FMT_COUNTERVALUE_ITEM_W: a name pointer, then PDH_FMT_COUNTERVALUE (status, padding, double).
                int itemSize = IntPtr.Size + 16;
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = arrayBuffer + i * itemSize;
                    uint cstatus = (uint)Marshal.ReadInt32(item, IntPtr.Size);
                    if (cstatus != PDH_CSTATUS_VALID_DATA && cstatus != PDH_CSTATUS_NEW_DATA) continue;
                    double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size + 8));
                    if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                    string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    if (name != null) visit(name, value);
                }
                return;
            }
        }

        public void Dispose()
        {
            if (query != IntPtr.Zero) { PdhCloseQuery(query); query = IntPtr.Zero; }
            if (arrayBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(arrayBuffer); arrayBuffer = IntPtr.Zero; }
            counters.Clear();
        }
    }
}
