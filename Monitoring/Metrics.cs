using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GpuClocksmith.Gpu;

namespace GpuClocksmith.Monitoring
{
    /// <summary>One reading of the whole system: GPU, CPU, RAM, the game in front, and extra sensors.</summary>
    public sealed class Sample
    {
        public DateTime Time { get; set; } = DateTime.Now;
        public GpuSnapshot? Gpu { get; set; }
        public double? Cpu { get; set; }
        public double? RamUsedMb { get; set; }
        public double? RamTotalMb { get; set; }
        public FrameStats? Frames { get; set; }

        /// <summary>System counters and hardware sensor readings, by metric key.</summary>
        public Dictionary<string, double?> Extra { get; set; } = new Dictionary<string, double?>();

        public double? X(string key) => Extra.TryGetValue(key, out var v) ? v : null;
    }

    public sealed class Metric
    {
        public string Key { get; }
        public string Name { get; }
        public string Short { get; }
        public string Unit { get; }
        public int Decimals { get; }
        public string Group { get; }
        public Func<Sample, double?> Get { get; }

        public Metric(string key, string name, string shortName, string unit, int decimals, string group, Func<Sample, double?> get)
        {
            Key = key; Name = name; Short = shortName; Unit = unit; Decimals = decimals; Group = group; Get = get;
        }

        public string Format(double? v) =>
            v is double d ? d.ToString(Decimals == 0 ? "0" : "0." + new string('0', Decimals), CultureInfo.InvariantCulture) : "–";
    }

    /// <summary>
    /// Every value GPU Clocksmith can graph, log and show in the on-screen display: the built-in readings
    /// plus every system sensor LibreHardwareMonitor reads (keys starting with "hw:" and the sensor's id).
    /// </summary>
    public static class Metrics
    {
        private const string Frames = "Frame rate";
        private const string GpuGroup = "GPU";
        private const string Sys = "CPU and system";

        public static readonly IReadOnlyList<Metric> All = new List<Metric>
        {
            new Metric("fps",        "Frame rate",             "FPS",        "FPS",  0, Frames, s => s.Frames?.Fps),
            new Metric("frametime",  "Frame time",             "Frame time", "ms",   1, Frames, s => s.Frames?.FrameTimeMs),
            new Metric("low1",       "1% low frame rate",      "1% low",     "FPS",  0, Frames, s => s.Frames?.Low1Fps),
            new Metric("low01",      "0.1% low frame rate",    "0.1% low",   "FPS",  0, Frames, s => s.Frames?.Low01Fps),
            new Metric("fpsPerWatt", "Frames per watt",        "FPS/W",      "FPS/W",2, Frames, s => s.Frames != null && s.Gpu?.PowerW > 0 ? Math.Round(s.Frames.Fps / s.Gpu.PowerW.Value, 2) : null),

            new Metric("gpuTemp",    "GPU temperature",        "GPU temp",   "°C",   0, GpuGroup, s => s.Gpu?.Temp),
            new Metric("gpuUsage",   "GPU usage",              "GPU load",   "%",    0, GpuGroup, s => s.Gpu?.Usage),
            new Metric("coreClock",  "Core clock",             "Core",       "MHz",  0, GpuGroup, s => s.Gpu?.CoreClock),
            new Metric("gpuVoltage", "Core voltage",           "Voltage",    "mV",   0, GpuGroup, s => s.Gpu?.VoltageMv),
            new Metric("memClock",   "Memory clock",           "Memory",     "MHz",  0, GpuGroup, s => s.Gpu?.MemClock),
            new Metric("power",      "Power draw",             "Power",      "W",    0, GpuGroup, s => s.Gpu?.PowerW),
            new Metric("powerPct",   "Power (% of default)",   "Power",      "%",    0, GpuGroup, s => s.Gpu?.PowerPct),
            new Metric("fan",        "Fan speed",              "Fan",        "%",    0, GpuGroup, s => s.Gpu?.Fan),
            new Metric("fanRpm",     "Fan 1 speed (RPM)",      "Fan 1",      "RPM",  0, GpuGroup, s => s.Gpu?.FanRpm),
            new Metric("fanRpm2",    "Fan 2 speed (RPM)",      "Fan 2",      "RPM",  0, GpuGroup, s => s.Gpu?.FanRpms is { Count: > 1 } r2 ? r2[1] : (double?)null),
            new Metric("fanRpm3",    "Fan 3 speed (RPM)",      "Fan 3",      "RPM",  0, GpuGroup, s => s.Gpu?.FanRpms is { Count: > 2 } r3 ? r3[2] : (double?)null),
            new Metric("vram",       "VRAM used",              "VRAM",       "MB",   0, GpuGroup, s => s.Gpu?.VramUsedMb),
            new Metric("vramPct",    "VRAM used (%)",          "VRAM",       "%",    0, GpuGroup, s => s.Gpu?.VramPct),
            new Metric("memLoad",    "Memory controller load", "Mem load",   "%",    0, GpuGroup, s => s.Gpu?.MemControllerLoad),
            new Metric("video",      "Video engine load",      "Video",      "%",    0, GpuGroup, s => s.Gpu?.VideoEngine),
            new Metric("encoder",    "Video encoder load",     "Encoder",    "%",    0, GpuGroup, s => s.Gpu?.Encoder),
            new Metric("decoder",    "Video decoder load",     "Decoder",    "%",    0, GpuGroup, s => s.Gpu?.Decoder),
            new Metric("pcieRx",     "PCIe receive",           "PCIe RX",    "MB/s", 0, GpuGroup, s => s.Gpu?.PcieRxMBs),
            new Metric("pcieTx",     "PCIe send",              "PCIe TX",    "MB/s", 0, GpuGroup, s => s.Gpu?.PcieTxMBs),
            new Metric("energy",     "Energy this session",    "Energy",     "Wh",   2, GpuGroup, s => s.Gpu?.EnergyWh),

            new Metric("cpu",        "CPU usage",              "CPU",        "%",    0, Sys, s => s.Cpu),
            new Metric("cpuMaxCore", "Busiest CPU core",       "CPU core",   "%",    0, Sys, s => s.X("cpuMaxCore")),
            new Metric("cpuClock",   "CPU clock",              "CPU clock",  "MHz",  0, Sys, s => s.X("cpuClock")),
            new Metric("cpuTemp",    "CPU temperature",        "CPU temp",   "°C",   0, Sys, s => s.X("cpuTemp")),
            new Metric("ram",        "RAM used",               "RAM",        "MB",   0, Sys, s => s.RamUsedMb),
            new Metric("ramPct",     "RAM used (%)",           "RAM",        "%",    0, Sys, s => s.RamTotalMb > 0 && s.RamUsedMb.HasValue ? Math.Round(s.RamUsedMb.Value * 100 / s.RamTotalMb.Value) : null),
            new Metric("diskRead",   "Disk read",              "Disk read",  "MB/s", 1, Sys, s => s.X("diskRead")),
            new Metric("diskWrite",  "Disk write",             "Disk write", "MB/s", 1, Sys, s => s.X("diskWrite")),
            new Metric("netDown",    "Network download",       "Download",   "MB/s", 2, Sys, s => s.X("netDown")),
            new Metric("netUp",      "Network upload",         "Upload",     "MB/s", 2, Sys, s => s.X("netUp")),
        };

        private static readonly Dictionary<string, Metric> ByKey = All.ToDictionary(m => m.Key);
        private static readonly ConcurrentDictionary<string, Metric> Dynamic = new ConcurrentDictionary<string, Metric>();

        public static bool IsKnown(string? key) =>
            key != null && (ByKey.ContainsKey(key) || (key.StartsWith("hw:", StringComparison.Ordinal) && !IsLegacyKey(key)));

        /// <summary>A HWiNFO sensor key from before 1.7.0 ("hw:F0000300-0-07000000"); the sensors now come from LibreHardwareMonitor ("hw:/amdcpu/0/temperature/2").</summary>
        public static bool IsLegacyKey(string? key) =>
            key != null && key.StartsWith("hw:", StringComparison.Ordinal) && key.Length > 3 && key[3] != '/';

        public static Metric? Find(string key) =>
            ByKey.TryGetValue(key, out var m) ? m : Dynamic.TryGetValue(key, out var d) ? d : null;

        /// <summary>Registers hardware sensor readings as metrics and copies their values into the sample.</summary>
        public static void AddHardware(IEnumerable<HwReading> readings, Sample into)
        {
            foreach (var r in readings)
            {
                into.Extra[r.Key] = r.Value;
                if (Dynamic.ContainsKey(r.Key)) continue;
                string key = r.Key;
                int decimals = r.Type switch { 2 => 3, 4 => 2, 5 => 1, _ => r.Value % 1 == 0 ? 0 : 1 };
                string shortName = r.Name.Length > 16 ? r.Name.Substring(0, 16) : r.Name;
                Dynamic[key] = new Metric(key, r.Name, shortName, r.Unit, decimals, "Hardware · " + r.Group, s => s.X(key));
            }
        }

        public static IEnumerable<Metric> DynamicMetrics => Dynamic.Values;

        /// <summary>Built-in values plus the listed extra keys (the hardware sensors in use).</summary>
        public static Dictionary<string, double?> Values(Sample s, IEnumerable<string>? extraKeys = null)
        {
            var d = All.ToDictionary(m => m.Key, m => m.Get(s));
            if (extraKeys != null)
                foreach (var k in extraKeys)
                    if (!d.ContainsKey(k)) d[k] = s.X(k);
            return d;
        }
    }
}
