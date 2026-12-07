using System;
using System.Collections.Generic;

namespace GpuClocksmith.Monitoring
{
    /// <summary>
    /// CPU clock, busiest core, disk and network from Windows' performance counters (the numbers
    /// Task Manager shows). No driver needed. Each reading is skipped quietly if its counter is missing.
    /// Call only from one thread (the sampler).
    ///
    /// All of them come from one PDH query that is collected once per reading (see PdhQuery for why that's
    /// much cheaper than .NET's PerformanceCounter, which re-read whole counter objects for every value).
    /// </summary>
    internal sealed class SystemSensors : IDisposable
    {
        private PdhQuery? pdh;
        private bool tried;

        private void Open()
        {
            tried = true;
            var q = new PdhQuery();
            if (!q.Ok) { q.Dispose(); return; }
            q.Add("perf", @"\Processor Information(_Total)\% Processor Performance");
            q.Add("freq", @"\Processor Information(_Total)\Processor Frequency");
            q.Add("cores", @"\Processor Information(*)\% Processor Utility");
            q.Add("diskRead", @"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
            q.Add("diskWrite", @"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
            q.Add("netRx", @"\Network Interface(*)\Bytes Received/sec");
            q.Add("netTx", @"\Network Interface(*)\Bytes Sent/sec");
            pdh = q;
        }

        public void Read(IDictionary<string, double?> into)
        {
            if (!tried) Open();
            var q = pdh;
            if (q == null || !q.Collect()) return;

            // CPU clock: base frequency × "% Processor Performance" (what Task Manager shows as Speed).
            if (q.Value("perf") is double perf && q.Value("freq") is double freq && perf > 0 && freq > 0)
                into["cpuClock"] = Math.Round(freq * perf / 100.0);

            // Busiest core: highest "% Processor Utility" of any logical processor (not the _Total ones).
            double max = -1;
            q.Each("cores", (name, v) =>
            {
                if (name.Contains("_Total", StringComparison.Ordinal)) return;
                max = Math.Max(max, Math.Min(100, v));
            });
            if (max >= 0) into["cpuMaxCore"] = Math.Round(max, 1);

            if (q.Value("diskRead") is double dr) into["diskRead"] = Math.Round(dr / 1048576.0, 1);
            if (q.Value("diskWrite") is double dw) into["diskWrite"] = Math.Round(dw / 1048576.0, 1);

            into["netDown"] = Sum(q, "netRx");
            into["netUp"] = Sum(q, "netTx");
        }

        private static double? Sum(PdhQuery q, string key)
        {
            double sum = 0;
            bool any = false;
            q.Each(key, (_, v) =>
            {
                if (v < 0) return;
                sum += v;
                any = true;
            });
            return any ? Math.Round(sum / 1048576.0, 2) : null;
        }

        public void Dispose()
        {
            pdh?.Dispose();
            pdh = null;
        }
    }
}
