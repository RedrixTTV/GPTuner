using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GpuClocksmith.Monitoring
{
    /// <summary>One recorded benchmark run: a timeline of readings plus the settings it ran with.</summary>
    public sealed class PerfRun
    {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public string Gpu { get; set; } = "";
        public string? Game { get; set; }
        /// <summary>The GPU settings during the run, as label → value ("Core offset" → "+150 MHz").</summary>
        public Dictionary<string, string> Settings { get; set; } = new Dictionary<string, string>();
        /// <summary>Seconds since Start, one per sample.</summary>
        public List<double> T { get; set; } = new List<double>();
        /// <summary>Metric key → one value per sample (null where the reading was missing).</summary>
        public Dictionary<string, List<double?>> Series { get; set; } = new Dictionary<string, List<double?>>();
    }

    /// <summary>
    /// Performance recording for "Benchmark compare". Only created when the feature is on in Settings;
    /// when it is off there is no recorder and nothing here runs.
    /// Keeps at most two runs on disk: the first run (A) and the latest run (B). Both are deleted once the
    /// comparison has been viewed.
    /// </summary>
    public sealed class PerfRecorder
    {
        /// <summary>What gets recorded (when the reading exists). Hardware sensors (hot spot, memory junction…) are added when they're on the overlay or graphs.</summary>
        public static readonly string[] Keys =
        {
            "fps", "frametime", "low1", "low01", "fpsPerWatt",
            "gpuTemp", "gpuUsage", "coreClock", "gpuVoltage", "memClock", "power", "powerPct",
            "fan", "fanRpm", "vram", "memLoad", "cpu", "cpuClock", "cpuMaxCore", "ram"
        };

        private static readonly string Folder = Path.Combine(AppSettings.Folder, "perf");
        private static string PathFor(string slot) => Path.Combine(Folder, $"run{slot}.json");
        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        private PerfRun? current;
        private DateTime started;
        public string? GpuKey { get; private set; }
        public bool Recording => current != null;
        public double Elapsed => current == null ? 0 : (DateTime.Now - started).TotalSeconds;
        public int Samples => current?.T.Count ?? 0;

        public void Start(string gpuKey, string gpuName, Dictionary<string, string> settingsSnapshot)
        {
            started = DateTime.Now;
            GpuKey = gpuKey;
            current = new PerfRun { Start = started, Gpu = gpuName, Settings = settingsSnapshot };
        }

        public void Add(IReadOnlyDictionary<string, double?> values, string? game)
        {
            var r = current;
            if (r == null) return;
            if (game != null && r.Game == null) r.Game = game;
            int n = r.T.Count;
            r.T.Add(Math.Round((DateTime.Now - started).TotalSeconds, 2));
            foreach (var kv in values)
            {
                if (!Keep(kv.Key)) continue;
                if (!r.Series.TryGetValue(kv.Key, out var list))
                {
                    list = new List<double?>(n + 64);
                    for (int i = 0; i < n; i++) list.Add(null);
                    r.Series[kv.Key] = list;
                }
                list.Add(kv.Value);
            }
            foreach (var list in r.Series.Values) while (list.Count < n + 1) list.Add(null); // a reading that went missing
        }

        private static bool Keep(string key) =>
            Array.IndexOf(Keys, key) >= 0
            || key.StartsWith("hw:", StringComparison.Ordinal); // only hardware sensor keys already in use reach the values

        /// <summary>Stops and saves: the first run becomes A, every later run replaces B. Returns the slot.</summary>
        public string? Stop()
        {
            var r = current;
            current = null;
            if (r == null || r.T.Count < 2) return null;
            r.End = DateTime.Now;
            string slot = File.Exists(PathFor("A")) ? "B" : "A";
            Directory.CreateDirectory(Folder);
            File.WriteAllText(PathFor(slot), JsonSerializer.Serialize(r, Json));
            return slot;
        }

        public void Discard() { current = null; }

        public static PerfRun? Load(string slot)
        {
            try { return File.Exists(PathFor(slot)) ? JsonSerializer.Deserialize<PerfRun>(File.ReadAllText(PathFor(slot)), Json) : null; }
            catch { return null; }
        }

        public static bool Has(string slot) => File.Exists(PathFor(slot));

        public static void DeleteAll()
        {
            foreach (var s in new[] { "A", "B" })
                try { if (File.Exists(PathFor(s))) File.Delete(PathFor(s)); } catch { /* in use: next time */ }
        }

        /// <summary>Average, minimum, maximum, 1st and 99th percentile of one series (nulls skipped).</summary>
        public static object? Stats(List<double?> series)
        {
            var v = series.Where(x => x.HasValue).Select(x => x!.Value).OrderBy(x => x).ToArray();
            if (v.Length == 0) return null;
            double P(double q) => v[Math.Clamp((int)Math.Floor(q * (v.Length - 1)), 0, v.Length - 1)];
            return new { avg = Math.Round(v.Average(), 2), min = v[0], max = v[^1], p1 = P(0.01), p99 = P(0.99), n = v.Length };
        }

        /// <summary>A run for the UI: stats from every sample, timelines thinned to at most 600 points.</summary>
        public static object Describe(PerfRun r)
        {
            int n = r.T.Count, step = Math.Max(1, (int)Math.Ceiling(n / 600.0));
            var idx = Enumerable.Range(0, n).Where(i => i % step == 0).ToList();
            return new
            {
                start = r.Start.ToString("dd MMM HH:mm:ss"),
                seconds = Math.Round((r.End - r.Start).TotalSeconds),
                gpu = r.Gpu,
                game = r.Game,
                settings = r.Settings,
                samples = n,
                t = idx.Select(i => r.T[i]),
                series = r.Series.ToDictionary(kv => kv.Key, kv => idx.Select(i => i < kv.Value.Count ? kv.Value[i] : null)),
                stats = r.Series.ToDictionary(kv => kv.Key, kv => Stats(kv.Value))
            };
        }
    }
}
