using System;
using System.Collections.Generic;
using GpuClocksmith.Monitoring;

namespace GpuClocksmith.Gpu
{
    /// <summary>
    /// GPU load and video-memory use for any adapter, from the Windows "GPU Engine" and
    /// "GPU Adapter Memory" performance counters (the numbers Task Manager shows).
    ///
    /// Read through one PDH query (see PdhQuery). "GPU Engine" has an instance per process per engine,
    /// often thousands; .NET's ReadCategory decoded all of its counters every second, PDH reads the one
    /// counter that's needed and computes the rates itself.
    /// </summary>
    internal sealed class GpuCounters : IDisposable
    {
        private PdhQuery? pdh;
        private bool tried;

        public sealed class Reading
        {
            public double? Usage { get; set; }
            public double? DedicatedMb { get; set; }
            public double? SharedMb { get; set; }
        }

        public Dictionary<string, Reading> Read()
        {
            var result = new Dictionary<string, Reading>(StringComparer.OrdinalIgnoreCase);
            Reading For(string luid)
            {
                if (!result.TryGetValue(luid, out var r)) result[luid] = r = new Reading();
                return r;
            }

            if (!tried)
            {
                tried = true;
                var q = new PdhQuery();
                if (q.Ok)
                {
                    q.Add("util", @"\GPU Engine(*)\Utilization Percentage");
                    q.Add("dedicated", @"\GPU Adapter Memory(*)\Dedicated Usage");
                    q.Add("shared", @"\GPU Adapter Memory(*)\Shared Usage");
                    pdh = q;
                }
                else q.Dispose();
            }
            var query = pdh;
            if (query == null || !query.Collect()) return result;

            // Instances look like pid_123_luid_0x..._0x..._phys_0_eng_3_engtype_3D. Each engine is summed over
            // the processes using it; an adapter's load is its busiest engine (as Task Manager shows it).
            var perEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            query.Each("util", (inst, v) =>
            {
                if (v <= 0) return;
                int l = inst.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                int ph = inst.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
                if (l < 0 || ph < l) return;
                string engineKey = inst.Substring(l); // drop the pid part: same engine across processes
                perEngine[engineKey] = perEngine.TryGetValue(engineKey, out double sum) ? sum + v : v;
            });
            foreach (var kv in perEngine)
            {
                int ph = kv.Key.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
                var r = For(kv.Key.Substring(0, ph));
                double v = Math.Min(100, kv.Value);
                r.Usage = Math.Round(Math.Max(r.Usage ?? 0, v), 1);
            }

            // Memory instances look like luid_0x..._0x..._phys_0; values are bytes.
            void Take(string key, Action<Reading, double> set) => query.Each(key, (inst, bytes) =>
            {
                int ph = inst.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
                if (ph < 0) return;
                set(For(inst.Substring(0, ph)), bytes / 1048576.0);
            });
            Take("dedicated", (r, v) => r.DedicatedMb = Math.Round((r.DedicatedMb ?? 0) + v));
            Take("shared", (r, v) => r.SharedMb = Math.Round((r.SharedMb ?? 0) + v));

            // Adapters that were seen but idle read as 0 % rather than "unknown".
            foreach (var r in result.Values) r.Usage ??= 0;
            return result;
        }

        public void Dispose()
        {
            pdh?.Dispose();
            pdh = null;
        }
    }
}
