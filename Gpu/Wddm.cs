using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace GpuClocksmith.Gpu
{
    /// <summary>A graphics adapter as Windows sees it (any vendor, integrated or discrete).</summary>
    public sealed class WddmAdapter
    {
        public uint LuidLow { get; set; }
        public int LuidHigh { get; set; }
        public string Name { get; set; } = "";
        public uint VendorId { get; set; }
        public uint DeviceId { get; set; }
        public uint SubVendorId { get; set; }
        public uint SubSystemId { get; set; }
        public ulong DedicatedBytes { get; set; }
        public ulong SharedBytes { get; set; }

        /// <summary>The Windows performance-counter instance prefix, e.g. luid_0x00000000_0x0000D1B5.</summary>
        public string LuidKey => $"luid_0x{LuidHigh:X8}_0x{LuidLow:X8}";

        /// <summary>As written in Windows device IDs: SUBSYS_xxxxxxxx.</summary>
        public uint Subsys => (SubSystemId << 16) | SubVendorId;
    }

    public sealed class WddmPerf
    {
        public double? Temp { get; set; }
        public double? FanRpm { get; set; }
        public double? PowerPct { get; set; }
        public double? MemClock { get; set; }
        public double? CoreClock { get; set; }
    }

    /// <summary>
    /// Vendor-neutral adapter list and sensors through the Windows display kernel interface
    /// (D3DKMT, the same source Task Manager uses). Works for NVIDIA, AMD and Intel.
    /// Sensors the driver doesn't report come back null.
    /// </summary>
    public static class Wddm
    {
        private const int STATUS_SUCCESS = 0;
        private const int KMTQAITYPE_GETSEGMENTSIZE = 3;
        private const int KMTQAITYPE_ADAPTERREGISTRYINFO = 8;
        private const int KMTQAITYPE_PHYSICALADAPTERDEVICEIDS = 31;
        private const int KMTQAITYPE_NODEPERFDATA = 61;
        private const int KMTQAITYPE_ADAPTERPERFDATA = 62;

        [StructLayout(LayoutKind.Sequential)]
        private struct ENUMADAPTERS2 { public uint NumAdapters; public IntPtr pAdapters; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADAPTERINFO { public uint hAdapter; public uint LuidLow; public int LuidHigh; public uint NumOfSources; public int bPrecisePresentRegionsPreferred; }

        [StructLayout(LayoutKind.Sequential)]
        private struct QUERYADAPTERINFO { public uint hAdapter; public int Type; public IntPtr pPrivateDriverData; public uint PrivateDriverDataSize; }

        [StructLayout(LayoutKind.Sequential)]
        private struct OPENADAPTERFROMLUID { public uint LuidLow; public int LuidHigh; public uint hAdapter; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CLOSEADAPTER { public uint hAdapter; }

        [StructLayout(LayoutKind.Sequential)]
        private struct QUERY_DEVICE_IDS
        {
            public uint PhysicalAdapterIndex;
            public uint VendorID, DeviceID, SubVendorID, SubSystemID, RevisionID, BusType;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SEGMENTSIZEINFO { public ulong DedicatedVideoMemorySize; public ulong DedicatedSystemMemorySize; public ulong SharedSystemMemorySize; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADAPTER_PERFDATA
        {
            public uint PhysicalAdapterIndex;
            public ulong MemoryFrequency;       // Hz
            public ulong MaxMemoryFrequency;
            public ulong MaxMemoryFrequencyOC;
            public ulong MemoryBandwidth;
            public ulong PCIEBandwidth;
            public uint FanRPM;
            public uint Power;                  // tenths of a percent of TDP
            public uint Temperature;            // tenths of a degree Celsius
            public byte PowerStateOverride;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NODE_PERFDATA
        {
            public uint NodeOrdinal;
            public uint PhysicalAdapterIndex;
            public ulong Frequency;             // Hz
            public ulong MaxFrequency;
            public ulong MaxFrequencyOC;
            public uint Voltage;
            public uint VoltageMax;
            public uint VoltageMaxOC;
            public ulong MaxTransitionLatency;
        }

        [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(ref ENUMADAPTERS2 args);
        [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref QUERYADAPTERINFO args);
        [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromLuid(ref OPENADAPTERFROMLUID args);
        [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref CLOSEADAPTER args);

        /// <summary>All hardware adapters (Microsoft's software renderers are left out).</summary>
        public static List<WddmAdapter> Enumerate()
        {
            var list = new List<WddmAdapter>();
            try
            {
                var e = new ENUMADAPTERS2();
                if (D3DKMTEnumAdapters2(ref e) != STATUS_SUCCESS || e.NumAdapters == 0 || e.NumAdapters > 64) return list;

                int size = Marshal.SizeOf<ADAPTERINFO>();
                IntPtr buf = Marshal.AllocHGlobal(size * (int)e.NumAdapters);
                try
                {
                    e.pAdapters = buf;
                    if (D3DKMTEnumAdapters2(ref e) != STATUS_SUCCESS) return list;
                    for (int i = 0; i < e.NumAdapters; i++)
                    {
                        var info = Marshal.PtrToStructure<ADAPTERINFO>(buf + i * size);
                        try
                        {
                            var a = Describe(info.hAdapter, info.LuidLow, info.LuidHigh);
                            if (a != null && a.VendorId != 0x1414 && a.VendorId != 0 && !list.Exists(x => x.LuidLow == a.LuidLow && x.LuidHigh == a.LuidHigh))
                                list.Add(a);
                        }
                        finally
                        {
                            var c = new CLOSEADAPTER { hAdapter = info.hAdapter };
                            D3DKMTCloseAdapter(ref c);
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch (EntryPointNotFoundException) { /* older than Windows 10 */ }
            catch (DllNotFoundException) { }
            return list;
        }

        private static WddmAdapter? Describe(uint h, uint luidLow, int luidHigh)
        {
            var ids = new QUERY_DEVICE_IDS();
            if (!Query(h, KMTQAITYPE_PHYSICALADAPTERDEVICEIDS, ref ids)) return null;

            var a = new WddmAdapter
            {
                LuidLow = luidLow,
                LuidHigh = luidHigh,
                VendorId = ids.VendorID,
                DeviceId = ids.DeviceID,
                SubVendorId = ids.SubVendorID,
                SubSystemId = ids.SubSystemID
            };

            // ADAPTERREGISTRYINFO: four WCHAR[260] strings, the first is the adapter name.
            const int regSize = 4 * 260 * 2;
            IntPtr reg = Marshal.AllocHGlobal(regSize);
            try
            {
                var q = new QUERYADAPTERINFO { hAdapter = h, Type = KMTQAITYPE_ADAPTERREGISTRYINFO, pPrivateDriverData = reg, PrivateDriverDataSize = regSize };
                if (D3DKMTQueryAdapterInfo(ref q) == STATUS_SUCCESS)
                {
                    var bytes = new byte[260 * 2];
                    Marshal.Copy(reg, bytes, 0, bytes.Length);
                    string name = Encoding.Unicode.GetString(bytes);
                    int nul = name.IndexOf('\0');
                    a.Name = (nul >= 0 ? name.Substring(0, nul) : name).Trim();
                }
            }
            finally { Marshal.FreeHGlobal(reg); }

            var seg = new SEGMENTSIZEINFO();
            if (Query(h, KMTQAITYPE_GETSEGMENTSIZE, ref seg))
            {
                a.DedicatedBytes = seg.DedicatedVideoMemorySize;
                a.SharedBytes = seg.SharedSystemMemorySize;
            }
            if (a.Name.Length == 0) a.Name = VendorName(a.VendorId) + " GPU";
            return a;
        }

        /// <summary>Temperature, fan, power, clocks — whatever this driver reports.</summary>
        public static WddmPerf? ReadPerf(WddmAdapter a)
        {
            try
            {
                var open = new OPENADAPTERFROMLUID { LuidLow = a.LuidLow, LuidHigh = a.LuidHigh };
                if (D3DKMTOpenAdapterFromLuid(ref open) != STATUS_SUCCESS) return null;
                try
                {
                    var p = new WddmPerf();
                    var perf = new ADAPTER_PERFDATA { PhysicalAdapterIndex = 0 };
                    if (Query(open.hAdapter, KMTQAITYPE_ADAPTERPERFDATA, ref perf))
                    {
                        double t = perf.Temperature / 10.0;
                        if (t > 1 && t < 150) p.Temp = Math.Round(t, 1);
                        if (perf.FanRPM > 0 && perf.FanRPM < 20000) p.FanRpm = perf.FanRPM;
                        if (perf.Power > 0 && perf.Power <= 2000) p.PowerPct = Math.Round(perf.Power / 10.0, 1);
                        if (perf.MemoryFrequency > 0 && perf.MemoryFrequency < 100_000_000_000UL) p.MemClock = Math.Round(perf.MemoryFrequency / 1e6);
                    }
                    var node = new NODE_PERFDATA { NodeOrdinal = 0, PhysicalAdapterIndex = 0 };
                    if (Query(open.hAdapter, KMTQAITYPE_NODEPERFDATA, ref node) && node.Frequency > 0 && node.Frequency < 10_000_000_000UL)
                        p.CoreClock = Math.Round(node.Frequency / 1e6);
                    return p;
                }
                finally
                {
                    var c = new CLOSEADAPTER { hAdapter = open.hAdapter };
                    D3DKMTCloseAdapter(ref c);
                }
            }
            catch (EntryPointNotFoundException) { return null; }
            catch (DllNotFoundException) { return null; }
        }

        private static bool Query<T>(uint h, int type, ref T data) where T : struct
        {
            int size = Marshal.SizeOf<T>();
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(data, p, false);
                var q = new QUERYADAPTERINFO { hAdapter = h, Type = type, pPrivateDriverData = p, PrivateDriverDataSize = (uint)size };
                if (D3DKMTQueryAdapterInfo(ref q) != STATUS_SUCCESS) return false;
                data = Marshal.PtrToStructure<T>(p);
                return true;
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        public static string VendorOf(uint vendorId) => vendorId switch
        {
            0x10DE => "nvidia",
            0x1002 or 0x1022 => "amd",
            0x8086 => "intel",
            _ => "other"
        };

        public static string VendorName(uint vendorId) => vendorId switch
        {
            0x10DE => "NVIDIA",
            0x1002 or 0x1022 => "AMD",
            0x8086 => "Intel",
            _ => "Other"
        };
    }
}
