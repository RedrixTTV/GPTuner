using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using GpuClocksmith.Gpu;
using Microsoft.Win32;

namespace GpuClocksmith.Import
{
    public sealed class AbImportResult
    {
        public string ProfileFile { get; set; } = "";
        public string? MainConfig { get; set; }
        public TuneState? Startup { get; set; }
        public Profile?[] Profiles { get; set; } = new Profile?[AppSettings.ProfileCount];
        public List<FanPoint>? FanCurve { get; set; }
        public List<string> Notes { get; set; } = new List<string>();
        public List<string> Candidates { get; set; } = new List<string>();
    }

    /// <summary>
    /// Reads MSI Afterburner's own files: the per-GPU profile file in its Profiles folder
    /// (VEN_xxxx&amp;DEV_xxxx&amp;SUBSYS_xxxxxxxx….cfg, with [Startup] and [Profile1]–[Profile5]) and
    /// MSIAfterburner.cfg for the software fan curve. Afterburner itself is not needed to be running.
    /// </summary>
    public static class AfterburnerImport
    {
        public static string? FindInstallFolder()
        {
            var candidates = new List<string>();
            foreach (var root in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Afterburner",
                                         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Afterburner" })
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(root);
                    if (key?.GetValue("InstallLocation") is string loc && loc.Length > 0) candidates.Add(loc);
                    if (key?.GetValue("DisplayIcon") is string icon && icon.Length > 0)
                    {
                        string? dir = Path.GetDirectoryName(icon.Trim('"'));
                        if (dir != null) candidates.Add(dir);
                    }
                }
                catch { /* no access */ }
            }
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "MSI Afterburner"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MSI Afterburner"));
            return candidates.FirstOrDefault(c => Directory.Exists(Path.Combine(c, "Profiles")));
        }

        /// <summary>Picks the profile file for this GPU by its PCI IDs, as Afterburner names them.</summary>
        public static string? FindProfileFile(string installFolder, GpuEntry gpu, out List<string> all)
        {
            all = new List<string>();
            string dir = Path.Combine(installFolder, "Profiles");
            try
            {
                all = Directory.GetFiles(dir, "VEN_*.cfg").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch { return null; }
            if (all.Count == 0) return null;

            string ven = $"VEN_{gpu.VendorId:X4}&DEV_{gpu.DeviceId:X4}";
            string sub = $"SUBSYS_{gpu.Subsys:X8}";
            var byDevice = all.Where(f => Path.GetFileName(f).StartsWith(ven, StringComparison.OrdinalIgnoreCase)).ToList();
            var exact = byDevice.Where(f => Path.GetFileName(f).IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (exact.Count > 1 && gpu.Nvml != null)
            {
                string bus = $"BUS_{gpu.Nvml.PciBus}&";
                var onBus = exact.FirstOrDefault(f => Path.GetFileName(f).IndexOf(bus, StringComparison.OrdinalIgnoreCase) >= 0);
                if (onBus != null) return onBus;
            }
            if (exact.Count > 0) return exact[0];
            if (byDevice.Count > 0) return byDevice[0];
            return all.Count == 1 ? all[0] : null;
        }

        public static AbImportResult Read(string profileFile, string? mainConfig, TuneState current, int? factoryTemp, GpuLimits? limits)
        {
            var result = new AbImportResult { ProfileFile = profileFile, MainConfig = mainConfig };
            var ini = ParseIni(File.ReadAllLines(profileFile));
            Dictionary<string, Dictionary<string, string>>? main = null;
            if (mainConfig != null && File.Exists(mainConfig))
            {
                try { main = ParseIni(File.ReadAllLines(mainConfig)); }
                catch (Exception ex) { result.Notes.Add("Couldn't read MSIAfterburner.cfg: " + ex.Message); }
            }

            // Software fan curve (global in Afterburner, shared by all its profiles).
            bool swFan = false;
            if (main != null && main.TryGetValue("Settings", out var settings))
            {
                swFan = Get(settings, "SwAutoFanControl") is string sw && sw.Trim() == "1";
                if (Get(settings, "SwAutoFanControlCurve") is string hex && hex.Trim().Length > 0)
                {
                    result.FanCurve = ParseFanCurve(hex.Trim());
                    if (result.FanCurve == null)
                        result.Notes.Add("Afterburner's fan curve is in a format GPU Clocksmith doesn't recognise, so your current GPU Clocksmith curve was kept.");
                }
            }
            else if (mainConfig == null)
            {
                result.Notes.Add("MSIAfterburner.cfg wasn't found, so the software fan curve wasn't imported.");
            }

            var notes = new HashSet<string>();
            if (ini.TryGetValue("Startup", out var startup))
                result.Startup = ToState(startup, current, factoryTemp, limits, swFan, result.FanCurve, notes);
            for (int i = 1; i <= AppSettings.ProfileCount; i++)
            {
                if (!ini.TryGetValue("Profile" + i, out var sec)) continue;
                var st = ToState(sec, current, factoryTemp, limits, swFan, result.FanCurve, notes);
                if (st != null) result.Profiles[i - 1] = new Profile { Name = "Afterburner " + i, State = st };
            }
            result.Notes.AddRange(notes);
            return result;
        }

        /// <summary>One Afterburner section → GPU Clocksmith settings. Null when the section is empty.</summary>
        private static TuneState? ToState(Dictionary<string, string> s, TuneState current, int? factoryTemp, GpuLimits? limits,
                                          bool swFan, List<FanPoint>? curve, HashSet<string> notes)
        {
            bool any = false;
            var st = current.Clone();
            st.Tune = new TuneValues { TempLimit = factoryTemp ?? limits?.TempDefault ?? 83 };

            // Core: a fixed offset (the Core slider) or a custom curve (the Ctrl+F editor).
            int? coreBoost = Mhz(Get(s, "CoreClkBoost"));
            var vf = Get(s, "VFCurve") is string vfHex && vfHex.Trim().Length > 0 ? ParseVfCurve(vfHex.Trim(), out string? vfProblem) : null;
            if (Get(s, "VFCurve") is string raw && raw.Trim().Length > 0 && vf == null)
                notes.Add("A saved voltage/frequency curve couldn't be read (" + (ParseVfCurveProblem(raw.Trim()) ?? "unknown format") + "), so its core offset was used instead.");
            if (vf != null && vf.Count > 0)
            {
                any = true;
                var active = vf.Select(p => p.Mhz).ToList();
                bool uniform = active.Max() - active.Min() <= 1;
                if (uniform)
                    st.Tune.CoreOffset = coreBoost is int cb && cb != 1000 ? cb : (int)Math.Round(active.Average());
                else
                {
                    st.Tune.CurveDeltas = vf;
                    st.Tune.CoreOffset = 0;
                }
            }
            else if (coreBoost is int core)
            {
                st.Tune.CoreOffset = core;
                any = true;
            }

            if (Mhz(Get(s, "MemClkBoost")) is int mem) { st.Tune.MemOffset = mem; any = true; }
            if (Int(Get(s, "PowerLimit")) is int pl && pl > 0) { st.Tune.PowerPct = pl; any = true; }
            if (Int(Get(s, "ThermalLimit")) is int tl && tl > 0) { st.Tune.TempLimit = tl; any = true; }
            if (Int(Get(s, "CoreVoltageBoost")) is int volt) { st.Tune.VoltageBoost = Math.Clamp(volt, 0, 100); any = true; }

            // Fans: FanMode 0 = automatic, 1 = manual at FanSpeed. In automatic mode Afterburner runs
            // its software curve when "SwAutoFanControl" is on, otherwise the card's own curve.
            string? fanMode = Get(s, "FanMode")?.Trim();
            int? fanSpeed = Int(Get(s, "FanSpeed"));
            if (!string.IsNullOrEmpty(fanMode))
            {
                any = true;
                if (fanMode == "1" && fanSpeed is int fs)
                {
                    st.FanMode = FanModes.Fixed;
                    st.FanFixed = Math.Clamp(fs, 0, 100);
                }
                else if (swFan && curve != null)
                {
                    st.FanMode = FanModes.Curve;
                    st.FanCurve = curve.Select(p => new FanPoint(p.Temp, p.Speed)).ToList();
                }
                else st.FanMode = FanModes.Auto;
            }
            else if (swFan && curve != null)
            {
                st.FanMode = FanModes.Curve;
                st.FanCurve = curve.Select(p => new FanPoint(p.Temp, p.Speed)).ToList();
            }

            // Fan 2, when Afterburner had it set differently from fan 1.
            string? fan2Mode = Get(s, "FanMode2")?.Trim();
            int? fan2Speed = Int(Get(s, "FanSpeed2"));
            if (!string.IsNullOrEmpty(fan2Mode))
            {
                var f2 = new FanSetting { Mode = st.FanMode, Fixed = st.FanFixed, Curve = st.FanCurve.Select(p => new FanPoint(p.Temp, p.Speed)).ToList(), Hysteresis = st.FanHysteresis };
                if (fan2Mode == "1" && fan2Speed is int s2) { f2.Mode = FanModes.Fixed; f2.Fixed = Math.Clamp(s2, 0, 100); }
                else if (fan2Mode == "0") f2.Mode = swFan && curve != null ? FanModes.Curve : FanModes.Auto;
                if (f2.Mode != st.FanMode || (f2.Mode == FanModes.Fixed && f2.Fixed != st.FanFixed))
                {
                    st.FanSync = false;
                    st.FanExtra = new List<FanSetting> { f2 };
                }
            }

            if (limits != null)
            {
                if (limits.CanCore) st.Tune.CoreOffset = Math.Clamp(st.Tune.CoreOffset, limits.CoreMin, limits.CoreMax);
                if (limits.CanMem) st.Tune.MemOffset = Math.Clamp(st.Tune.MemOffset, limits.MemMin, limits.MemMax);
                if (limits.CanPower) st.Tune.PowerPct = Math.Clamp(st.Tune.PowerPct, limits.PowerMinPct, limits.PowerMaxPct);
                if (limits.CanTemp) st.Tune.TempLimit = Math.Clamp(st.Tune.TempLimit, limits.TempMin, limits.TempMax);
            }
            st.Sanitize();
            return any ? st : null;
        }

        /// <summary>
        /// Afterburner's VFCurve blob: a 12-byte header (format 0x00020000, point count, reserved) then
        /// per point three little-endian floats: voltage (mV), stock clock (MHz), offset (MHz). Points
        /// with no stock clock (the 225/255 MHz placeholders) aren't in use. Anything after the points
        /// (lock and temperature data in newer versions) is ignored.
        /// </summary>
        public static List<CurveDelta>? ParseVfCurve(string hex, out string? problem)
        {
            problem = ParseVfCurveProblem(hex);
            if (problem != null) return null;
            byte[] b = Convert.FromHexString(hex);
            int count = BitConverter.ToInt32(b, 4);
            var list = new List<CurveDelta>();
            for (int i = 0; i < count; i++)
            {
                int o = 12 + i * 12;
                float mv = BitConverter.ToSingle(b, o), stock = BitConverter.ToSingle(b, o + 4), off = BitConverter.ToSingle(b, o + 8);
                if (stock < 300 || mv < 400 || mv > 1300) continue;
                list.Add(new CurveDelta((int)Math.Round(mv), (int)Math.Round(off)));
            }
            return list.Count >= 2 ? list : null;
        }

        private static string? ParseVfCurveProblem(string hex)
        {
            byte[] b;
            try { b = Convert.FromHexString(hex); }
            catch { return "not hexadecimal"; }
            if (b.Length < 12) return "too short";
            uint version = BitConverter.ToUInt32(b, 0);
            if (version >> 16 != 2) return $"format {version >> 16}.{version & 0xFFFF}, expected 2.x";
            int count = BitConverter.ToInt32(b, 4);
            if (count < 2 || count > 255) return $"{count} points";
            if (b.Length < 12 + count * 12) return "shorter than its point count";
            for (int i = 0; i < count; i++)
            {
                float mv = BitConverter.ToSingle(b, 12 + i * 12), off = BitConverter.ToSingle(b, 12 + i * 12 + 8);
                if (float.IsNaN(mv) || float.IsNaN(off) || Math.Abs(off) > 3000) return "implausible values";
            }
            return null;
        }

        /// <summary>Afterburner stores clock offsets in kHz (150000 = +150 MHz).</summary>
        private static int? Mhz(string? v)
        {
            if (Int(v) is not int n) return null;
            return (int)Math.Round(n / 1000.0);
        }

        private static int? Int(string? v)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            v = v.Trim();
            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) return i;
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return (int)Math.Round(d);
            return null;
        }

        private static string? Get(Dictionary<string, string> s, string key) => s.TryGetValue(key, out var v) ? v : null;

        /// <summary>
        /// Afterburner's fan curve (SwAutoFanControlCurve): a 12-byte header (format 0x00010000, point
        /// count, reserved) then up to 30 points of two little-endian floats: temperature (°C) and fan
        /// speed (%), sorted by temperature. Accepted only if every point makes sense.
        /// </summary>
        public static List<FanPoint>? ParseFanCurve(string hex)
        {
            byte[] b;
            try { b = Convert.FromHexString(hex); }
            catch { return null; }
            if (b.Length < 12 || BitConverter.ToUInt32(b, 0) >> 16 != 1) return null;
            int count = BitConverter.ToInt32(b, 4);
            if (count < 1 || count > 30 || b.Length < 12 + count * 8) return null;

            var pts = new List<FanPoint>();
            for (int i = 0; i < count; i++)
            {
                float t = BitConverter.ToSingle(b, 12 + i * 8), sp = BitConverter.ToSingle(b, 12 + i * 8 + 4);
                if (float.IsNaN(t) || float.IsNaN(sp) || t < -50 || t > 150 || sp < 0 || sp > 100) return null;
                if (pts.Count > 0 && t <= pts[pts.Count - 1].Temp) return null;
                pts.Add(new FanPoint((int)Math.Round(t), (int)Math.Round(sp)));
            }
            if (pts.Count == 1) pts.Add(new FanPoint(Math.Min(100, pts[0].Temp + 10), pts[0].Speed));
            if (pts.Count > 12)
                pts = Enumerable.Range(0, 12).Select(i => pts[(int)Math.Round(i * (pts.Count - 1) / 11.0)]).ToList();
            return FanCurve.Sanitize(pts);
        }

        private static Dictionary<string, Dictionary<string, string>> ParseIni(IEnumerable<string> lines)
        {
            var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string>? cur = null;
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    string name = line.Substring(1, line.Length - 2).Trim();
                    if (!result.TryGetValue(name, out cur)) result[name] = cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0 || cur == null) continue;
                cur[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            return result;
        }
    }
}
