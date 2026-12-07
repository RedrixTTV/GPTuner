using System;
using System.Collections.Generic;
using System.Linq;

namespace GpuClocksmith.Gpu
{
    /// <summary>One GPU in the switcher: any vendor, integrated or discrete.</summary>
    public sealed class GpuEntry
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string Vendor { get; set; } = "other";      // nvidia | amd | intel | other
        public bool Integrated { get; set; }
        public double? VramMb { get; set; }
        public uint VendorId { get; set; }
        public uint DeviceId { get; set; }
        public uint Subsys { get; set; }

        /// <summary>Present for NVIDIA cards: full tuning and sensors through NVML.</summary>
        public NvmlGpu? Nvml { get; set; }

        /// <summary>Present when Windows lists the adapter: load, VRAM and driver-reported sensors.</summary>
        public WddmAdapter? Wddm { get; set; }

        /// <summary>All fans together (the usual, linked mode).</summary>
        public FanController Fan { get; } = new FanController();

        /// <summary>One controller per fan, used when the fans are set separately.</summary>
        public List<FanController> PerFan { get; } = new List<FanController>();

        public bool Tunable => Nvml != null;

        /// <summary>
        /// Off in Settings → Graphics cards (the default for monitor-only cards): GPU Clocksmith lists the card there
        /// but doesn't show it in the switcher, read it, tune it or touch its fans.
        /// </summary>
        public bool Ignored { get; set; }
    }

    public static class GpuCatalog
    {
        /// <summary>
        /// Builds the GPU list: every hardware adapter Windows reports, with NVIDIA cards matched to
        /// their NVML device so they can be tuned. Discrete cards come first, like other tuners.
        /// </summary>
        public static List<GpuEntry> Build(string? nvmlError)
        {
            var adapters = Wddm.Enumerate();
            var nvml = new List<NvmlGpu>();
            if (nvmlError == null)
            {
                int count = NvmlGpu.ListNames().Count;
                for (int i = 0; i < count; i++)
                {
                    var g = NvmlGpu.Open(i, out _);
                    if (g != null && nvml.All(x => x.Index != g.Index)) nvml.Add(g);
                }
            }

            var entries = new List<GpuEntry>();
            var unmatched = new List<NvmlGpu>(nvml);
            foreach (var a in adapters)
            {
                var e = new GpuEntry
                {
                    Name = a.Name,
                    Vendor = Wddm.VendorOf(a.VendorId),
                    VendorId = a.VendorId,
                    DeviceId = a.DeviceId,
                    Subsys = a.Subsys,
                    Wddm = a,
                    VramMb = a.DedicatedBytes > 0 ? Math.Round(a.DedicatedBytes / 1048576.0) : (double?)null,
                    // Integrated GPUs have little or no memory of their own and borrow system RAM.
                    Integrated = a.DedicatedBytes < 1UL << 30
                };
                if (e.Vendor == "nvidia")
                {
                    var match = unmatched.FirstOrDefault(n => n.PciDevice == a.DeviceId && n.PciSubsys == a.Subsys)
                                ?? unmatched.FirstOrDefault(n => n.PciDevice == a.DeviceId)
                                ?? unmatched.FirstOrDefault(n => string.Equals(n.Name, a.Name, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        unmatched.Remove(match);
                        e.Nvml = match;
                        for (int f = 0; f < match.Limits.FanCount; f++) e.PerFan.Add(new FanController(f));
                        e.Name = match.Name;
                        e.Integrated = false;
                    }
                }
                entries.Add(e);
            }

            // NVIDIA cards Windows didn't list (rare: e.g. compute-only mode) still get tuning.
            foreach (var n in unmatched)
            {
                var ne = new GpuEntry
                {
                    Name = n.Name,
                    Vendor = "nvidia",
                    VendorId = 0x10DE,
                    DeviceId = n.PciDevice,
                    Subsys = n.PciSubsys,
                    Nvml = n
                };
                for (int f = 0; f < n.Limits.FanCount; f++) ne.PerFan.Add(new FanController(f));
                entries.Add(ne);
            }

            entries = entries.OrderBy(e => e.Integrated).ToList();

            // Stable keys across restarts: vendor, device and board IDs, plus a counter for identical cards.
            var seen = new Dictionary<string, int>();
            foreach (var e in entries)
            {
                string baseKey = $"{e.VendorId:X4}-{e.DeviceId:X4}-{e.Subsys:X8}";
                seen[baseKey] = seen.TryGetValue(baseKey, out int n) ? n + 1 : 0;
                e.Key = $"{baseKey}-{seen[baseKey]}";
            }
            return entries;
        }
    }
}
