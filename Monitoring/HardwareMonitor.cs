using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibreHardwareMonitor.Hardware;

namespace GpuClocksmith.Monitoring
{
    /// <summary>One sensor reading, in the units GPU Clocksmith shows everywhere.</summary>
    public sealed class HwReading
    {
        public string Key { get; set; } = "";
        public string Group { get; set; } = "";
        public string Name { get; set; } = "";
        public string Unit { get; set; } = "";
        /// <summary>1 temperature, 2 voltage, 3 fan, 4 current, 5 power, 6 clock, 7 usage, 8 other (sets the decimals).</summary>
        public int Type { get; set; }
        public double Value { get; set; }
    }

    /// <summary>One fan header or fan controller channel that software can drive (motherboard, fan hub, AIO).</summary>
    public sealed class CaseFanChannel
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Device { get; set; } = "";
        /// <summary>Duty the channel reports now, in %.</summary>
        public double? Percent { get; set; }
        public double? Rpm { get; set; }
        public double Min { get; set; }
        public double Max { get; set; } = 100;
    }

    /// <summary>Which devices a reading has to refresh. Devices left out keep their last readings for the
    /// sensor list, but nothing reads them, so the library doesn't spend time asking the hardware.</summary>
    public sealed class HardwareNeeds
    {
        /// <summary>Refresh everything (the Sensors or Case fans page is on screen).</summary>
        public bool All { get; set; }
        /// <summary>Refresh the CPU (its temperature is in use).</summary>
        public bool Cpu { get; set; }
        /// <summary>Readings in use ("hw:…"): the devices they come from are refreshed.</summary>
        public ISet<string> Keys { get; set; } = new HashSet<string>();
    }

    /// <summary>
    /// Every system sensor (CPU and motherboard temperatures, voltages, fans, drives, memory, GPU hot spot and
    /// memory junction…) and every case fan channel, through LibreHardwareMonitor (MPL-2.0).
    ///
    /// CPU, motherboard and fan-header access needs the PawnIO driver; without it those parts are simply
    /// missing and everything else still works. Opening the library takes a few seconds, so it opens on a
    /// background task the first time readings are asked for. All library calls go through one lock: the
    /// sampler thread reads and drives the fans, the UI thread only releases fans on exit.
    /// </summary>
    public sealed class HardwareMonitor : IDisposable
    {
        private readonly object sync = new object();
        private Computer? computer;
        private Task? opening;
        private volatile bool ready;
        private string? openError;

        /// <summary>The last readings, fan channels and controls of each top-level device.</summary>
        private sealed class DeviceCache
        {
            public readonly List<HwReading> Readings = new List<HwReading>();
            public readonly List<CaseFanChannel> Fans = new List<CaseFanChannel>();
            public readonly Dictionary<string, IControl> Controls = new Dictionary<string, IControl>();
        }
        private readonly Dictionary<IHardware, DeviceCache> cache = new Dictionary<IHardware, DeviceCache>();
        /// <summary>Reading key → the top-level device it comes from.</summary>
        private readonly Dictionary<string, IHardware> ownerOf = new Dictionary<string, IHardware>();

        /// <summary>Channels GPU Clocksmith has put under software control (id → control).</summary>
        private readonly Dictionary<string, IControl> driven = new Dictionary<string, IControl>();
        private Dictionary<string, IControl> controls = new Dictionary<string, IControl>();
        /// <summary>When each driven channel was last written. Boards can drop a software duty (sleep, BIOS
        /// watchdogs), so the duty is written again at least every 30 s even when it hasn't changed.</summary>
        private readonly Dictionary<string, long> lastWrite = new Dictionary<string, long>();
        private const long RewriteMs = 30_000;

        /// <summary>Next SetFan writes every channel again (after sleep).</summary>
        public void RewriteAll()
        {
            lock (sync) lastWrite.Clear();
        }

        public static bool PawnIoInstalled
        {
            get
            {
                try { return LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled; }
                catch { return false; }
            }
        }

        public static string? PawnIoVersion
        {
            get
            {
                try { return LibreHardwareMonitor.PawnIo.PawnIo.Version?.ToString(); }
                catch { return null; }
            }
        }

        /// <summary>Starts opening the library in the background (safe to call again).</summary>
        public void EnsureOpen()
        {
            if (opening != null) return;
            opening = Task.Run(() =>
            {
                try
                {
                    var c = new Computer
                    {
                        IsCpuEnabled = true,
                        IsGpuEnabled = true,
                        IsMemoryEnabled = true,
                        IsMotherboardEnabled = true,
                        IsControllerEnabled = true,
                        IsStorageEnabled = true,
                        IsNetworkEnabled = true,
                        IsPsuEnabled = true,
                        IsBatteryEnabled = true,
                        IsPowerMonitorEnabled = true
                    };
                    c.Open();
                    lock (sync) computer = c;
                    ready = true;
                }
                catch (Exception ex)
                {
                    openError = ex.Message;
                }
            });
        }

        /// <summary>
        /// Refreshes the devices that are needed and returns their readings (null while starting or on failure),
        /// plus every case fan channel found. GPUs are always refreshed (fan stop safety, fan speeds, voltage),
        /// and so is any device not read yet. Call from the sampler thread.
        /// </summary>
        public List<HwReading>? Read(HardwareNeeds needs, out string status, out List<CaseFanChannel> fans)
        {
            fans = new List<CaseFanChannel>();
            EnsureOpen();
            if (openError != null) { status = "Couldn't start the sensor library: " + openError; return null; }
            if (!ready) { status = "Starting system sensors…"; return null; }

            lock (sync)
            {
                var c = computer;
                if (c == null) { status = "System sensors are off."; return null; }
                try
                {
                    var wanted = new HashSet<IHardware>();
                    if (!needs.All)
                        foreach (var k in needs.Keys)
                            if (ownerOf.TryGetValue(k, out var owner)) wanted.Add(owner);

                    var list = new List<HwReading>(256);
                    var found = new Dictionary<string, IControl>();
                    var alive = new HashSet<IHardware>();
                    int total = 0;
                    foreach (var hw in c.Hardware)
                    {
                        alive.Add(hw);
                        bool known = cache.TryGetValue(hw, out var dev);
                        bool refresh = needs.All || !known || IsGpu(hw)
                                    || (needs.Cpu && hw.HardwareType == HardwareType.Cpu)
                                    || wanted.Contains(hw);
                        if (refresh || dev == null)
                        {
                            UpdateTree(hw);
                            dev = new DeviceCache();
                            Collect(hw, null, dev.Readings, dev.Fans, dev.Controls, new HashSet<string>());
                            cache[hw] = dev;
                            foreach (var r in dev.Readings) ownerOf[r.Key] = hw;
                            list.AddRange(dev.Readings);
                        }
                        fans.AddRange(dev.Fans);
                        foreach (var kv in dev.Controls) found[kv.Key] = kv.Value;
                        total += dev.Readings.Count;
                    }
                    // Devices that went away (a USB fan hub unplugged).
                    foreach (var gone in cache.Keys.Where(h => !alive.Contains(h)).ToList()) cache.Remove(gone);
                    foreach (var k in ownerOf.Where(kv => !alive.Contains(kv.Value)).Select(kv => kv.Key).ToList()) ownerOf.Remove(k);

                    controls = found;
                    status = $"{total} readings from {CountHardware(c)} devices"
                        + (PawnIoInstalled ? "." : ". Install PawnIO for CPU and motherboard sensors and case fan control.");
                    return list;
                }
                catch (Exception ex)
                {
                    status = "Couldn't read system sensors: " + ex.Message;
                    return null;
                }
            }
        }

        private static int CountHardware(Computer c)
        {
            int n = 0;
            foreach (var h in c.Hardware) n += 1 + h.SubHardware.Length;
            return n;
        }

        private static void Collect(IHardware hw, IHardware? parent, List<HwReading> list, List<CaseFanChannel> fans, Dictionary<string, IControl> found, HashSet<string> seen)
        {
            string group = GroupName(hw, parent);
            bool isGpu = IsGpu(hw) || (parent != null && IsGpu(parent));

            // A name used by sensors of different kinds ("Core #1" clock, load and temperature) gets its kind added.
            var kinds = hw.Sensors.GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.Select(s => s.SensorType).Distinct().Count());

            foreach (var s in hw.Sensors)
            {
                if (s.Value is not float raw || float.IsNaN(raw) || float.IsInfinity(raw)) continue;
                var (unit, type, value) = Convert(s.SensorType, raw);
                string name = s.Name;
                if (kinds.TryGetValue(s.Name, out int k) && k > 1) name += " " + KindWord(s.SensorType);
                // The library sometimes gives two sensors the same id (NVIDIA load sensors, for one). The second
                // gets its name added, which stays the same from run to run, so every reading has its own key.
                string key = "hw:" + s.Identifier;
                if (!seen.Add(key))
                {
                    string baseKey = key + "/" + new string(s.Name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                    key = baseKey;
                    for (int n = 2; !seen.Add(key); n++) key = baseKey + "-" + n;
                }
                list.Add(new HwReading
                {
                    Key = key,
                    Group = group,
                    Name = name,
                    Unit = unit,
                    Type = type,
                    Value = value
                });
            }

            // Fan channels software can drive. GPU fans stay with the Tune and Fan curve pages.
            if (!isGpu)
            {
                foreach (var s in hw.Sensors.Where(s => s.SensorType == SensorType.Control && s.Control != null))
                {
                    var ctl = s.Control;
                    string id = s.Identifier.ToString();
                    found[id] = ctl;
                    var rpm = hw.Sensors.FirstOrDefault(f => f.SensorType == SensorType.Fan && f.Index == s.Index)?.Value;
                    fans.Add(new CaseFanChannel
                    {
                        Id = id,
                        Name = s.Name,
                        Device = parent != null ? parent.Name + " · " + hw.Name : hw.Name,
                        Percent = s.Value is float p ? Math.Round(p, 1) : null,
                        Rpm = rpm is float r ? Math.Round(r) : null,
                        Min = Math.Max(0, ctl.MinSoftwareValue),
                        Max = ctl.MaxSoftwareValue > 0 ? Math.Min(100, ctl.MaxSoftwareValue) : 100
                    });
                }
            }

            foreach (var sub in hw.SubHardware) Collect(sub, hw, list, fans, found, seen);
        }

        private static bool IsGpu(IHardware h) =>
            h.HardwareType == HardwareType.GpuNvidia || h.HardwareType == HardwareType.GpuAmd || h.HardwareType == HardwareType.GpuIntel;

        /// <summary>"GPU: NVIDIA GeForce RTX 4080 SUPER", "Motherboard: ASUS … · Nuvoton NCT6799D", "CPU: AMD Ryzen 7 7800X3D".</summary>
        private static string GroupName(IHardware hw, IHardware? parent)
        {
            var top = parent ?? hw;
            string kind = top.HardwareType switch
            {
                HardwareType.Cpu => "CPU",
                HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
                HardwareType.Motherboard => "Motherboard",
                HardwareType.SuperIO => "Motherboard",
                HardwareType.Memory => "Memory",
                HardwareType.Storage => "Drive",
                HardwareType.Network => "Network",
                HardwareType.Cooler => "Cooler",
                HardwareType.EmbeddedController => "Embedded controller",
                HardwareType.Psu => "Power supply",
                HardwareType.Battery => "Battery",
                HardwareType.PowerMonitor => "Power monitor",
                _ => "Device"
            };
            return parent != null ? $"{kind}: {parent.Name} · {hw.Name}" : $"{kind}: {hw.Name}";
        }

        private static string KindWord(SensorType t) => t switch
        {
            SensorType.Voltage => "voltage",
            SensorType.Current => "current",
            SensorType.Power => "power",
            SensorType.Clock => "clock",
            SensorType.Temperature => "temperature",
            SensorType.Load => "load",
            SensorType.Frequency => "frequency",
            SensorType.Fan => "speed",
            SensorType.Flow => "flow",
            SensorType.Control => "duty",
            SensorType.Level => "level",
            SensorType.Factor => "factor",
            SensorType.Data or SensorType.SmallData => "data",
            SensorType.Throughput => "rate",
            SensorType.TimeSpan => "time",
            SensorType.Timing => "timing",
            SensorType.Energy => "energy",
            SensorType.Noise => "noise",
            SensorType.Conductivity => "conductivity",
            SensorType.Humidity => "humidity",
            _ => ""
        };

        /// <summary>
        /// The library's units turned into the ones GPU Clocksmith already uses: °C, V, A, W,
        /// MHz, %, RPM, MB, GB, MB/s, Wh. Bytes per second become MB/s and milliwatt-hours become Wh.
        /// </summary>
        public static (string unit, int type, double value) Convert(SensorType t, float v) => t switch
        {
            SensorType.Temperature => ("°C", 1, Math.Round(v, 1)),
            SensorType.Voltage => ("V", 2, Math.Round(v, 3)),
            SensorType.Fan => ("RPM", 3, Math.Round(v)),
            SensorType.Current => ("A", 4, Math.Round(v, 2)),
            SensorType.Power => ("W", 5, Math.Round(v, 1)),
            SensorType.Clock => ("MHz", 6, Math.Round(v, 1)),
            SensorType.Load => ("%", 7, Math.Round(v, 1)),
            SensorType.Control => ("%", 7, Math.Round(v, 1)),
            SensorType.Level => ("%", 7, Math.Round(v, 1)),
            SensorType.Humidity => ("%", 7, Math.Round(v, 1)),
            SensorType.Frequency => ("Hz", 8, Math.Round(v, 1)),
            SensorType.Flow => ("L/h", 8, Math.Round(v, 1)),
            SensorType.Factor => ("x", 8, Math.Round(v, 3)),
            SensorType.Data => ("GB", 8, Math.Round(v, 2)),
            SensorType.SmallData => ("MB", 8, Math.Round(v)),
            SensorType.Throughput => ("MB/s", 8, Math.Round(v / 1048576.0, 2)),
            SensorType.TimeSpan => ("s", 8, Math.Round(v)),
            SensorType.Timing => ("ns", 8, Math.Round(v, 2)),
            SensorType.Energy => ("Wh", 8, Math.Round(v / 1000.0, 3)),
            SensorType.Noise => ("dBA", 8, Math.Round(v, 1)),
            SensorType.Conductivity => ("µS/cm", 8, Math.Round(v, 1)),
            _ => ("", 8, Math.Round(v, 2))
        };

        /// <summary>Sets a channel to a duty in % (clamped to what the channel allows), or back to the board's own control (null).</summary>
        public bool SetFan(string id, double? percent)
        {
            lock (sync)
            {
                if (!controls.TryGetValue(id, out var ctl)) return false;
                try
                {
                    if (percent is double p)
                    {
                        float min = Math.Max(0, ctl.MinSoftwareValue);
                        float max = ctl.MaxSoftwareValue > 0 ? Math.Min(100, ctl.MaxSoftwareValue) : 100;
                        float v = (float)Math.Clamp(p, min, max);
                        long now = Environment.TickCount64;
                        bool stale = !lastWrite.TryGetValue(id, out long at) || now - at >= RewriteMs;
                        if (stale || ctl.ControlMode != ControlMode.Software || Math.Abs(ctl.SoftwareValue - v) >= 0.5f)
                        {
                            ctl.SetSoftware(v);
                            lastWrite[id] = now;
                        }
                        driven[id] = ctl;
                    }
                    else if (driven.Remove(id))
                    {
                        lastWrite.Remove(id);
                        ctl.SetDefault();
                    }
                    return true;
                }
                catch { return false; }
            }
        }

        /// <summary>Every channel GPU Clocksmith drove goes back to the board's own control. Safe from any thread.</summary>
        public void ReleaseFans(int waitMs = 1000)
        {
            if (!Monitor.TryEnter(sync, waitMs)) return;
            try
            {
                foreach (var ctl in driven.Values)
                {
                    try { ctl.SetDefault(); } catch { /* best effort */ }
                }
                driven.Clear();
                lastWrite.Clear();
            }
            finally { Monitor.Exit(sync); }
        }

        public void Dispose()
        {
            ReleaseFans();
            lock (sync)
            {
                try { computer?.Close(); } catch { /* closing */ }
                computer = null;
                ready = false;
                cache.Clear();
                ownerOf.Clear();
            }
        }

        /// <summary>Updates a device and its sub-devices (the library's own update walk, for one device).</summary>
        private static void UpdateTree(IHardware hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware) UpdateTree(sub);
        }
    }
}
