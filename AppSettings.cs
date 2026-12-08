using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GpuClocksmith.Gpu;
using GpuClocksmith.Monitoring;

namespace GpuClocksmith
{
    /// <summary>Settings for one fan when the fans are controlled separately.</summary>
    public sealed class FanSetting
    {
        public string Mode { get; set; } = FanModes.Auto;
        public int Fixed { get; set; } = 50;
        public List<FanPoint> Curve { get; set; } = Gpu.FanCurve.Default();
        public int Hysteresis { get; set; } = 3;

        public FanSetting Clone() => new FanSetting
        {
            Mode = Mode, Fixed = Fixed, Hysteresis = Hysteresis,
            Curve = Curve.Select(p => new FanPoint(p.Temp, p.Speed)).ToList()
        };

        public void Sanitize()
        {
            if (!FanModes.IsValid(Mode)) Mode = FanModes.Auto;
            Fixed = Math.Clamp(Fixed, 0, 100);
            Curve = Gpu.FanCurve.Sanitize(Curve);
            Hysteresis = Math.Clamp(Hysteresis, 0, 10);
        }
    }

    /// <summary>Everything one Apply sends to the card: clocks, limits and fan.</summary>
    public sealed class TuneState
    {
        public TuneValues Tune { get; set; } = new TuneValues();
        public string FanMode { get; set; } = FanModes.Auto;
        public int FanFixed { get; set; } = 50;
        public List<FanPoint> FanCurve { get; set; } = Gpu.FanCurve.Default();
        public int FanHysteresis { get; set; } = 3;

        /// <summary>Curve mode only: stop the fans while the GPU is below FanStopBelow.</summary>
        public bool FanStop { get; set; }

        /// <summary>Fan stop temperature, 0–45 °C (capped for safety).</summary>
        public int FanStopBelow { get; set; } = 30;

        /// <summary>True: every fan follows the settings above. False: fan 1 uses them, fans 2+ use FanExtra.</summary>
        public bool FanSync { get; set; } = true;
        public List<FanSetting> FanExtra { get; set; } = new List<FanSetting>();

        public TuneState Clone() => new TuneState
        {
            Tune = Tune.Clone(),
            FanMode = FanMode,
            FanFixed = FanFixed,
            FanCurve = FanCurve.Select(p => new FanPoint(p.Temp, p.Speed)).ToList(),
            FanHysteresis = FanHysteresis,
            FanStop = FanStop,
            FanStopBelow = FanStopBelow,
            FanSync = FanSync,
            FanExtra = FanExtra.Select(f => f.Clone()).ToList()
        };

        /// <summary>The settings for one fan (index 0 = the main settings).</summary>
        public FanSetting FanFor(int index)
        {
            if (FanSync || index == 0)
                return new FanSetting { Mode = FanMode, Fixed = FanFixed, Curve = FanCurve, Hysteresis = FanHysteresis };
            return index - 1 < FanExtra.Count ? FanExtra[index - 1]
                : new FanSetting { Mode = FanMode, Fixed = FanFixed, Curve = FanCurve, Hysteresis = FanHysteresis };
        }

        public void Sanitize()
        {
            Tune ??= new TuneValues();
            if (!FanModes.IsValid(FanMode)) FanMode = FanModes.Auto;
            FanFixed = Math.Clamp(FanFixed, 0, 100);
            FanCurve = Gpu.FanCurve.Sanitize(FanCurve);
            FanHysteresis = Math.Clamp(FanHysteresis, 0, 10);
            FanStopBelow = Math.Clamp(FanStopBelow, 0, Gpu.FanController.MaxStopTemp);
            FanExtra = (FanExtra ?? new List<FanSetting>()).Where(f => f != null).Take(7).ToList();
            foreach (var f in FanExtra) f.Sanitize();
        }
    }

    public sealed class Profile
    {
        public string Name { get; set; } = "";
        public TuneState State { get; set; } = new TuneState();

        /// <summary>
        /// Parts this profile changes when applied (null or empty = everything, a full snapshot).
        /// Any of: clocks, memory, power, temperature, voltage, fans.
        /// </summary>
        public List<string>? Sections { get; set; }

        public static readonly string[] AllSections = { "clocks", "memory", "power", "temperature", "voltage", "fans" };

        /// <summary>The profile laid over the current settings, keeping whatever it doesn't include.</summary>
        public TuneState MergeOnto(TuneState current)
        {
            if (Sections == null || Sections.Count == 0) return State.Clone();
            var r = current.Clone();
            var p = State;
            bool Has(string s) => Sections.Contains(s);
            if (Has("clocks"))
            {
                r.Tune.CoreOffset = p.Tune.CoreOffset;
                r.Tune.CurveDeltas = p.Tune.CurveDeltas?.Select(d => new CurveDelta(d.Mv, d.Mhz)).ToList();
                r.Tune.CurveEnabled = p.Tune.CurveEnabled;
                r.Tune.MaxClock = p.Tune.MaxClock;
                r.Tune.MinClock = p.Tune.MinClock;
            }
            if (Has("memory"))
            {
                r.Tune.MemOffset = p.Tune.MemOffset;
                r.Tune.MemMaxClock = p.Tune.MemMaxClock;
                r.Tune.MemMinClock = p.Tune.MemMinClock;
            }
            if (Has("power")) { r.Tune.PowerPct = p.Tune.PowerPct; r.Tune.PowerW = p.Tune.PowerW; }
            if (Has("temperature")) r.Tune.TempLimit = p.Tune.TempLimit;
            if (Has("voltage")) r.Tune.VoltageBoost = p.Tune.VoltageBoost;
            if (Has("fans"))
            {
                r.FanMode = p.FanMode; r.FanFixed = p.FanFixed; r.FanHysteresis = p.FanHysteresis;
                r.FanStop = p.FanStop; r.FanStopBelow = p.FanStopBelow;
                r.FanCurve = p.FanCurve.Select(x => new FanPoint(x.Temp, x.Speed)).ToList();
                r.FanSync = p.FanSync;
                r.FanExtra = p.FanExtra.Select(f => f.Clone()).ToList();
            }
            return r;
        }
    }

    public sealed class HotkeySetting
    {
        public uint Mods { get; set; }
        public uint Key { get; set; }
        public string Text { get; set; } = "";
    }

    public sealed class OsdSettings
    {
        public bool Enabled { get; set; } = true;
        public List<string> Items { get; set; } = new List<string> { "fps", "frametime", "low1", "gpuTemp", "gpuUsage", "coreClock", "memClock", "power", "vram", "cpu" };
        public string Corner { get; set; } = "tl";
        public int OffsetX { get; set; } = 16;
        public int OffsetY { get; set; } = 16;
        public double Scale { get; set; } = 1.0;
        public double Opacity { get; set; } = 0.6;
        /// <summary>Label colour: "auto" follows the selected GPU's brand, or a #RRGGBB colour.</summary>
        public string Accent { get; set; } = "auto";
        public bool Graph { get; set; } = true;
        public bool OnlyInGames { get; set; } = true;
        public bool HideFromCapture { get; set; }

        /// <summary>
        /// Use WPF's AllowsTransparency window (copied to DWM as a bitmap on every change) instead of the
        /// lighter directly composed one. Only for systems where the default draws a black box.
        /// </summary>
        public bool CompatibleWindow { get; set; }

        /// <summary>"pinned" (click-through, in a corner over the game) or "floating" (movable, any monitor).</summary>
        public string Mode { get; set; } = "pinned";
        public bool Locked { get; set; }
        public double FloatX { get; set; } = 60;
        public double FloatY { get; set; } = 60;

        /// <summary>Process name to always follow (empty = the game in front, then the last one).</summary>
        public string Track { get; set; } = "";

        /// <summary>Apps that never get the OSD or an FPS reading (process names, without .exe).</summary>
        public List<string> Exclude { get; set; } = new List<string> { "chrome", "msedge", "firefox", "opera", "brave", "explorer", "discord", "spotify", "steamwebhelper" };

        public bool IsExcluded(string? processName) =>
            processName != null && Exclude.Any(x => string.Equals(x, processName, StringComparison.OrdinalIgnoreCase));

        public void Sanitize()
        {
            Items = (Items ?? new List<string>()).Where(Metrics.IsKnown).Distinct().ToList();
            Exclude = (Exclude ?? new List<string>())
                .Select(x => (x ?? "").Trim())
                .Select(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? x.Substring(0, x.Length - 4) : x)
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(64)
                .ToList();
            if (Corner is not ("tl" or "tr" or "bl" or "br")) Corner = "tl";
            if (Mode != "floating") Mode = "pinned";
            Track = (Track ?? "").Trim();
            if (double.IsNaN(FloatX) || double.IsNaN(FloatY)) { FloatX = 60; FloatY = 60; }
            OffsetX = Math.Clamp(OffsetX, 0, 2000);
            OffsetY = Math.Clamp(OffsetY, 0, 2000);
            Scale = Math.Clamp(Scale, 0.6, 2.5);
            Opacity = Math.Clamp(Opacity, 0, 1);
            if (Accent != "auto" && (string.IsNullOrWhiteSpace(Accent) || !System.Text.RegularExpressions.Regex.IsMatch(Accent, "^#[0-9A-Fa-f]{6}$")))
                Accent = "auto";
        }
    }

    /// <summary>Saved to %AppData%\GPU Clocksmith\settings.json.</summary>
    public sealed class MemTestResult
    {
        public DateTime At { get; set; }
        public string Gpu { get; set; } = "";
        public int MemOffset { get; set; }
        public int MemClock { get; set; }
        public int Seconds { get; set; }
        public int TestedMb { get; set; }
        public long Errors { get; set; }
        public double BandwidthGBs { get; set; }
        public bool Passed { get; set; }
        public string? Note { get; set; }
    }

    public sealed class AppSettings
    {
        public const int ProfileCount = 5;

        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GPU Clocksmith");

        private static string FilePath => Path.Combine(Folder, "settings.json");

        /// <summary>The GPU picked in the switcher (see GpuEntry.Key).</summary>
        public string? SelectedGpu { get; set; }

        /// <summary>
        /// On/off choices from Settings → Graphics cards, by GpuEntry.Key. A card with no entry uses its default:
        /// on for cards GPU Clocksmith can tune, off for monitor-only cards (see GpuDefaultOn). Off = never shown, read,
        /// tuned or fan-controlled.
        /// </summary>
        public Dictionary<string, bool> GpuEnabled { get; set; } = new Dictionary<string, bool>();

        /// <summary>
        /// Tunable cards start on, monitor-only cards start off. A PC with no tunable card at all starts with
        /// its discrete cards on (or every card, if it has none), so GPU Clocksmith isn't empty on first run.
        /// </summary>
        public static bool GpuDefaultOn(GpuEntry g, IReadOnlyList<GpuEntry> all)
        {
            if (g.Tunable) return true;
            if (all.Any(x => x.Tunable)) return false;
            return !g.Integrated || all.All(x => x.Integrated);
        }

        public bool IsGpuOn(GpuEntry g, IReadOnlyList<GpuEntry> all) =>
            GpuEnabled.TryGetValue(g.Key, out bool on) ? on : GpuDefaultOn(g, all);

        /// <summary>What was last applied to each tunable GPU, by GpuEntry.Key.</summary>
        public Dictionary<string, TuneState> AppliedByGpu { get; set; } = new Dictionary<string, TuneState>();

        public TuneState AppliedFor(string key)
        {
            if (!AppliedByGpu.TryGetValue(key, out var st))
                AppliedByGpu[key] = st = new TuneState();
            return st;
        }

        /// <summary>Re-apply on start: 0 = the last applied settings, 1–5 = that profile.</summary>
        public bool ApplyAtStartup { get; set; }
        public int StartupProfile { get; set; }

        public Profile?[] Profiles { get; set; } = new Profile?[ProfileCount];

        /// <summary>The card's own temperature target, read before GPU Clocksmith ever changed it.</summary>
        public Dictionary<string, int> FactoryTempLimit { get; set; } = new Dictionary<string, int>();

        public OsdSettings Osd { get; set; } = new OsdSettings();

        public Dictionary<string, HotkeySetting> Hotkeys { get; set; } = DefaultHotkeys();

        /// <summary>Readings shown as graphs on the Monitor page (built-in and system sensor keys).</summary>
        public List<string> Graphs { get; set; } = new List<string> { "fps", "frametime", "low1", "gpuTemp", "gpuUsage", "coreClock", "gpuVoltage", "memClock", "power", "fan", "vram", "cpu", "cpuClock", "ram" };

        /// <summary>Read every system sensor (CPU and motherboard temperatures, hot spot, VRM, fans…) through LibreHardwareMonitor.</summary>
        public bool HardwareSensors { get; set; } = true;

        /// <summary>Case fan channels (motherboard headers, fan hubs) and the tray's quiet / full-speed override.</summary>
        public CaseFanSettings CaseFans { get; set; } = new CaseFanSettings();

        /// <summary>Readings shown as their own icon in the notification area, by metric key.</summary>
        public List<string> TrayItems { get; set; } = new List<string>();

        /// <summary>Sensor keys from the HWiNFO reader used before 1.7.0 that were on the overlay or graphs and had to be dropped.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public int LegacySensorsRemoved { get; private set; }

        /// <summary>NVML memory-offset units per GPU (by UUID), learned from NVIDIA's P-state offsets.</summary>
        public Dictionary<string, double> MemScale { get; set; } = new Dictionary<string, double>();

        /// <summary>Voltage/frequency curve self-test results per GPU (by UUID).</summary>
        public Dictionary<string, GpuClocksmith.Gpu.VfCalibration> VfCalibrations { get; set; } = new Dictionary<string, GpuClocksmith.Gpu.VfCalibration>();

        public int PollMs { get; set; } = 1000;
        public bool LogEnabled { get; set; }
        public string LogFolder { get; set; } = DefaultLogFolder;

        /// <summary>Apply to every identical card (same model and board) at once.</summary>
        public bool SyncSimilar { get; set; } = true;

        /// <summary>Re-apply settings after sleep or hibernation (the driver resets some of them).</summary>
        public bool ReapplyOnResume { get; set; } = true;

        /// <summary>Go back to the previous settings if the display driver crashes soon after an apply.</summary>
        public bool CrashGuard { get; set; } = true;

        /// <summary>Seconds after sign-in before GPU Clocksmith starts (Start with Windows).</summary>
        public int StartupDelaySec { get; set; } = 10;

        public bool CloseToTray { get; set; } = true;

        /// <summary>Performance recording and the Benchmark compare page. Off: none of it runs.</summary>
        public bool PerfRecording { get; set; } = true;
        public bool StartMinimized { get; set; }

        /// <summary>Memory tab results, newest first (at most 50).</summary>
        public List<MemTestResult> MemTests { get; set; } = new List<MemTestResult>();

        /// <summary>Seconds between read-back checks of what was applied (0 = only right after applying).</summary>
        public int VerifyIntervalSec { get; set; } = 30;

        /// <summary>Put the applied settings back when a check finds the driver drifted from them.</summary>
        public bool AutoReapply { get; set; }

        public static string DefaultLogFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "GPU Clocksmith Logs");

        public static readonly string[] HotkeyIds = { "osd", "profile1", "profile2", "profile3", "profile4", "profile5", "reset", "nextGpu", "curve", "boostLock", "perfRecord" };

        private static Dictionary<string, HotkeySetting> DefaultHotkeys()
        {
            const uint ctrlAlt = 0x0002 | 0x0001; // MOD_CONTROL | MOD_ALT
            var d = new Dictionary<string, HotkeySetting>
            {
                ["osd"] = new HotkeySetting { Mods = ctrlAlt, Key = 0x4F, Text = "Ctrl + Alt + O" },
                ["nextGpu"] = new HotkeySetting { Mods = ctrlAlt, Key = 0x47, Text = "Ctrl + Alt + G" },
                ["perfRecord"] = new HotkeySetting { Mods = ctrlAlt, Key = 0x52, Text = "Ctrl + Alt + R" }
            };
            for (int i = 1; i <= ProfileCount; i++)
                d["profile" + i] = new HotkeySetting { Mods = ctrlAlt, Key = (uint)(0x30 + i), Text = "Ctrl + Alt + " + i };
            return d;
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (loaded != null)
                    {
                        loaded.Sanitize();
                        return loaded;
                    }
                }
            }
            catch { /* corrupt file: fall back to defaults */ }
            var fresh = new AppSettings();
            fresh.Sanitize();
            return fresh;
        }

        private void Sanitize()
        {
            AppliedByGpu ??= new Dictionary<string, TuneState>();
            GpuEnabled ??= new Dictionary<string, bool>();
            foreach (var k in GpuEnabled.Keys.Where(string.IsNullOrWhiteSpace).ToList()) GpuEnabled.Remove(k);
            foreach (var st in AppliedByGpu.Values) st?.Sanitize();
            foreach (var k in AppliedByGpu.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) AppliedByGpu.Remove(k);
            if (Profiles == null || Profiles.Length != ProfileCount)
            {
                var old = Profiles ?? Array.Empty<Profile?>();
                Profiles = new Profile?[ProfileCount];
                for (int i = 0; i < Math.Min(old.Length, ProfileCount); i++) Profiles[i] = old[i];
            }
            foreach (var p in Profiles)
            {
                if (p == null) continue;
                p.State ??= new TuneState();
                p.State.Sanitize();
                p.Name ??= "";
                p.Sections = p.Sections?.Where(x => Profile.AllSections.Contains(x)).Distinct().ToList();
            }
            StartupProfile = Math.Clamp(StartupProfile, 0, ProfileCount);
            FactoryTempLimit ??= new Dictionary<string, int>();
            Osd ??= new OsdSettings();
            int before = (Osd.Items?.Count(Metrics.IsLegacyKey) ?? 0) + (Graphs?.Count(Metrics.IsLegacyKey) ?? 0);
            LegacySensorsRemoved = before;
            Osd.Sanitize();
            Hotkeys ??= DefaultHotkeys();
            foreach (var id in HotkeyIds)
                if (!Hotkeys.ContainsKey(id)) Hotkeys[id] = new HotkeySetting();
            PollMs = Math.Clamp(PollMs, 250, 5000);
            VerifyIntervalSec = VerifyIntervalSec == 0 ? 0 : Math.Clamp(VerifyIntervalSec, 5, 3600);
            StartupDelaySec = Math.Clamp(StartupDelaySec, 0, 300);
            Graphs = (Graphs ?? new List<string>()).Where(Metrics.IsKnown).Distinct().Take(64).ToList();
            CaseFans ??= new CaseFanSettings();
            CaseFans.Sanitize();
            TrayItems = (TrayItems ?? new List<string>()).Where(Metrics.IsKnown).Distinct().Take(12).ToList();
            MemScale ??= new Dictionary<string, double>();
            VfCalibrations ??= new Dictionary<string, GpuClocksmith.Gpu.VfCalibration>();
            if (string.IsNullOrWhiteSpace(LogFolder)) LogFolder = DefaultLogFolder;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, FilePath, true);
            }
            catch { /* not fatal */ }
        }
    }
}
