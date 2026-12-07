using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using GpuClocksmith.Gpu;

namespace GpuClocksmith.Monitoring
{
    /// <summary>What one case fan channel does.</summary>
    public sealed class CaseFanSetting
    {
        /// <summary>auto (the board's own control), fixed or curve.</summary>
        public string Mode { get; set; } = FanModes.Auto;
        public int Fixed { get; set; } = 50;
        public List<FanPoint> Curve { get; set; } = CaseFanSettings.DefaultCurve();
        public int Hysteresis { get; set; } = 3;

        /// <summary>Temperature the curve follows: cpu, gpu, max (the hotter of the two) or a sensor key ("hw:…").</summary>
        public string Source { get; set; } = "cpu";

        public void Sanitize()
        {
            if (!FanModes.IsValid(Mode)) Mode = FanModes.Auto;
            Fixed = Math.Clamp(Fixed, 0, 100);
            Curve = FanCurve.Sanitize(Curve ?? CaseFanSettings.DefaultCurve());
            Hysteresis = Math.Clamp(Hysteresis, 0, 10);
            if (string.IsNullOrWhiteSpace(Source) || !(Source is "cpu" or "gpu" or "max" || Source.StartsWith("hw:", StringComparison.Ordinal)))
                Source = "cpu";
        }
    }

    public sealed class CaseFanSettings
    {
        public const string Normal = "normal", Quiet = "quiet", Full = "full";

        /// <summary>normal (each channel's own setting), quiet (every channel at QuietPercent) or full (100 %).</summary>
        public string Override { get; set; } = Normal;

        /// <summary>Duty for every channel in quiet mode.</summary>
        public int QuietPercent { get; set; } = 35;

        /// <summary>Quiet mode steps aside while the CPU or GPU is at or above this temperature.</summary>
        public int QuietLimit { get; set; } = 80;

        /// <summary>Per channel, by the channel's sensor id. Replaced, never changed in place: the sampler reads it.</summary>
        public Dictionary<string, CaseFanSetting> Channels { get; set; } = new Dictionary<string, CaseFanSetting>();

        public static List<FanPoint> DefaultCurve() => new List<FanPoint>
        {
            new FanPoint(30, 30), new FanPoint(50, 40), new FanPoint(60, 50),
            new FanPoint(70, 65), new FanPoint(80, 85), new FanPoint(90, 100)
        };

        public CaseFanSetting For(string id) => Channels.TryGetValue(id, out var c) ? c : new CaseFanSetting();

        public void Sanitize()
        {
            if (Override is not (Normal or Quiet or Full)) Override = Normal;
            QuietPercent = Math.Clamp(QuietPercent, 20, 100);
            QuietLimit = Math.Clamp(QuietLimit, 60, 95);
            Channels ??= new Dictionary<string, CaseFanSetting>();
            foreach (var k in Channels.Where(kv => kv.Value == null || string.IsNullOrWhiteSpace(kv.Key)).Select(kv => kv.Key).ToList())
                Channels.Remove(k);
            foreach (var c in Channels.Values) c.Sanitize();
        }
    }

    /// <summary>
    /// Runs the case fans once per reading: quiet and full-speed overrides, then each channel's own mode.
    /// A curve whose temperature goes missing hands the channel back to the board. Runs on the sampler thread.
    /// </summary>
    public sealed class CaseFanController
    {
        private sealed class ChannelState
        {
            public double LastSpeed = -1;
            public double AnchorTemp;
        }

        private readonly Dictionary<string, ChannelState> states = new Dictionary<string, ChannelState>();

        /// <summary>Duty GPU Clocksmith set on each channel this tick (null: the board's own control).</summary>
        public ConcurrentDictionary<string, double?> Commanded { get; } = new ConcurrentDictionary<string, double?>();

        /// <summary>True while quiet mode is on but stepped aside because the CPU or GPU is hot.</summary>
        public bool QuietSuspended { get; private set; }

        public void Tick(HardwareMonitor hw, CaseFanSettings cfg, IReadOnlyList<CaseFanChannel> channels,
                         Func<string, double?> temperature, double? cpuTemp, double? gpuTemp)
        {
            bool hot = (cpuTemp ?? 0) >= cfg.QuietLimit || (gpuTemp ?? 0) >= cfg.QuietLimit;
            QuietSuspended = cfg.Override == CaseFanSettings.Quiet && hot;

            foreach (var ch in channels)
            {
                double? target = null;
                if (cfg.Override == CaseFanSettings.Full) target = 100;
                else if (cfg.Override == CaseFanSettings.Quiet && !hot) target = cfg.QuietPercent;
                else
                {
                    var set = cfg.For(ch.Id);
                    if (set.Mode == FanModes.Fixed) target = set.Fixed;
                    else if (set.Mode == FanModes.Curve)
                    {
                        double? t = set.Source switch
                        {
                            "cpu" => cpuTemp,
                            "gpu" => gpuTemp,
                            "max" => cpuTemp.HasValue || gpuTemp.HasValue ? Math.Max(cpuTemp ?? double.MinValue, gpuTemp ?? double.MinValue) : null,
                            _ => temperature(set.Source)
                        };
                        target = t is double temp ? FollowCurve(ch.Id, set, temp) : null;
                    }
                }

                if (target is double pct)
                {
                    pct = Math.Clamp(pct, ch.Min, ch.Max);
                    hw.SetFan(ch.Id, pct);
                    Commanded[ch.Id] = Math.Round(pct);
                }
                else
                {
                    hw.SetFan(ch.Id, null);
                    Commanded[ch.Id] = null;
                    states.Remove(ch.Id);
                }
            }
        }

        /// <summary>Curve with hysteresis: speeds up at once, slows down only after cooling by the hysteresis.</summary>
        private double FollowCurve(string id, CaseFanSetting set, double temp)
        {
            if (!states.TryGetValue(id, out var st)) states[id] = st = new ChannelState();
            double want = FanCurve.Evaluate(set.Curve, temp);
            if (st.LastSpeed < 0 || want >= st.LastSpeed || temp <= st.AnchorTemp - set.Hysteresis)
            {
                st.LastSpeed = want;
                st.AnchorTemp = temp;
            }
            return st.LastSpeed;
        }

        /// <summary>The CPU temperature to use: the package (or Tctl/Tdie) sensor, else the hottest CPU reading.</summary>
        public static double? CpuTemperature(IEnumerable<HwReading>? readings)
        {
            if (readings == null) return null;
            var cpu = readings.Where(r => r.Type == 1 && r.Group.StartsWith("CPU:", StringComparison.Ordinal) && r.Value > 0 && r.Value < 125).ToList();
            if (cpu.Count == 0) return null;
            var best = cpu.FirstOrDefault(r => r.Name.StartsWith("CPU Package", StringComparison.OrdinalIgnoreCase))
                    ?? cpu.FirstOrDefault(r => r.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase))
                    ?? cpu.FirstOrDefault(r => r.Name.Contains("Package", StringComparison.OrdinalIgnoreCase));
            return best?.Value ?? cpu.Max(r => r.Value);
        }
    }
}
