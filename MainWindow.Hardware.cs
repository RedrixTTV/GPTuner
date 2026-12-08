using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using GpuClocksmith.Gpu;
using GpuClocksmith.Monitoring;
using GpuClocksmith.Shell;
using GpuClocksmith.Ui;

namespace GpuClocksmith
{
    /// <summary>
    /// System sensors and case fans through LibreHardwareMonitor, and readings pinned to the notification area.
    /// </summary>
    public partial class MainWindow
    {
        private readonly HardwareMonitor hardware = new HardwareMonitor();
        private readonly CaseFanController caseFans = new CaseFanController();
        /// <summary>Channels found in the last reading. Replaced, never changed in place: the UI thread reads it.</summary>
        private volatile List<CaseFanChannel> caseChannels = new List<CaseFanChannel>();
        private volatile bool caseFansPageOpen;
        private TraySensors? traySensors;

        public const string PawnIoPage = "https://pawnio.eu/";

        /// <summary>Sampler thread: every system sensor, plus the CPU temperature as its own reading.</summary>
        private List<HwReading>? ReadHardware(Dictionary<string, double?> extra)
        {
            if (!settings.HardwareSensors)
            {
                hwStatus = "Off";
                if (caseChannels.Count > 0) caseChannels = new List<CaseFanChannel>();
                hardware.ReleaseFans();
                return null;
            }
            var list = hardware.Read(HardwareNeedsNow(), out string st, out var chans);
            hwStatus = st;
            if (list != null) caseChannels = chans;
            if (CaseFanController.CpuTemperature(list) is double cpuT) extra["cpuTemp"] = Math.Round(cpuT, 1);
            return list;
        }

        /// <summary>
        /// Sampler thread: which devices this reading has to refresh. Everything while the Sensors or Case fans
        /// page is on screen; otherwise the GPUs, the devices behind readings in the overlay, graphs, tray and
        /// case fan curves, and the CPU while its temperature is in use (window open, logging, recording,
        /// overlay, graphs, tray or case fans). Drives, network, memory and the rest are then left alone.
        /// </summary>
        private HardwareNeeds HardwareNeedsNow()
        {
            var n = new HardwareNeeds();
            try
            {
                bool shown = !backgroundNow;
                n.All = shown && (sensorsPageOpen || caseFansPageOpen);
                if (n.All) return n;
                var keys = new HashSet<string>(UsedExtraKeys());
                var cf = settings.CaseFans;
                bool caseCpu = false;
                if (cf.Override != CaseFanSettings.Full)
                {
                    caseCpu = cf.Override == CaseFanSettings.Quiet; // quiet steps aside when the CPU is hot
                    foreach (var ch in cf.Channels.Values.ToList())
                    {
                        if (ch.Mode != FanModes.Curve) continue;
                        if (ch.Source is "cpu" or "max") caseCpu = true;
                        else if (ch.Source.StartsWith("hw:", StringComparison.Ordinal)) keys.Add(ch.Source);
                    }
                }
                n.Keys = keys;
                n.Cpu = shown || caseCpu || settings.LogEnabled || perf != null
                     || settings.Osd.Items.Contains("cpuTemp") || settings.Graphs.Contains("cpuTemp") || settings.TrayItems.Contains("cpuTemp");
            }
            catch
            {
                // A setting changed while it was read: refresh everything this once.
                n.All = true;
            }
            return n;
        }

        /// <summary>Sampler thread: quiet / full-speed override, then each channel's own mode.</summary>
        private void RunCaseFans(List<HwReading>? hw, GpuSnapshot? snap, Dictionary<string, double?> extra)
        {
            var chans = caseChannels;
            if (hw == null || chans.Count == 0) return;
            double? cpu = extra.TryGetValue("cpuTemp", out var c) ? c : null;
            // The hottest GPU (core temperature), not just the one on screen: case fans cool all of them.
            double? gpu = snap?.Temp;
            foreach (var r in hw.Where(r => r.Type == 1 && r.Group.StartsWith("GPU:", StringComparison.Ordinal) && r.Name == "GPU Core" && r.Value > 0 && r.Value < 125))
                gpu = Math.Max(gpu ?? double.MinValue, r.Value);
            var byKey = new Dictionary<string, double>();
            foreach (var r in hw) byKey[r.Key] = r.Value;
            try
            {
                caseFans.Tick(hardware, settings.CaseFans, chans, key => byKey.TryGetValue(key, out var v) ? v : null, cpu, gpu);
            }
            catch { /* a channel went away: the next reading finds the new set */ }
        }

        private object CaseFanState()
        {
            var cfg = settings.CaseFans;
            var chans = caseChannels;
            return new
            {
                available = settings.HardwareSensors,
                pawnIo = HardwareMonitor.PawnIoInstalled,
                pawnIoVersion = HardwareMonitor.PawnIoVersion,
                status = hwStatus,
                @override = cfg.Override,
                quietPercent = cfg.QuietPercent,
                quietLimit = cfg.QuietLimit,
                quietSuspended = caseFans.QuietSuspended,
                channels = chans.Select(ch =>
                {
                    var set = cfg.For(ch.Id);
                    caseFans.Commanded.TryGetValue(ch.Id, out var cmd);
                    return new
                    {
                        id = ch.Id,
                        name = ch.Name,
                        device = ch.Device,
                        percent = ch.Percent,
                        rpm = ch.Rpm,
                        min = ch.Min,
                        max = ch.Max,
                        commanded = cmd,
                        mode = set.Mode,
                        @fixed = set.Fixed,
                        curve = set.Curve,
                        hysteresis = set.Hysteresis,
                        source = set.Source
                    };
                }),
                // Temperatures a curve can follow: the CPU, the GPU, the hotter of the two, or any temperature sensor.
                sources = Metrics.DynamicMetrics.Where(m => m.Unit == "°C")
                    .OrderBy(m => m.Group).ThenBy(m => m.Name)
                    .Select(m => new { key = m.Key, name = m.Name, group = m.Group.Replace("Hardware · ", "") })
            };
        }

        private void PushCaseFans()
        {
            if (UiReady) Post(new { type = "caseFans", state = CaseFanState() });
        }

        /// <summary>Messages for system sensors, case fans and tray readings. True when handled.</summary>
        private bool HandleHardwareMessage(string? type, JsonElement m)
        {
            switch (type)
            {
                case "hardwareSensors":
                    settings.HardwareSensors = m.GetProperty("value").GetBoolean();
                    if (!settings.HardwareSensors) hardware.ReleaseFans();
                    ScheduleSave();
                    PushState();
                    return true;

                case "caseFansPage":
                    caseFansPageOpen = m.GetProperty("open").GetBoolean();
                    if (caseFansPageOpen) PushCaseFans();
                    return true;

                case "caseFan":
                {
                    string id = m.Str("id");
                    if (string.IsNullOrWhiteSpace(id)) return true;
                    var cur = settings.CaseFans.For(id);
                    var set = new CaseFanSetting
                    {
                        Mode = cur.Mode, Fixed = cur.Fixed, Hysteresis = cur.Hysteresis, Source = cur.Source,
                        Curve = cur.Curve.Select(p => new FanPoint(p.Temp, p.Speed)).ToList()
                    };
                    if (m.TryGetProperty("mode", out var mode)) set.Mode = mode.GetString() ?? FanModes.Auto;
                    if (m.TryGetProperty("fixed", out var fx)) set.Fixed = (int)Math.Round(fx.GetDouble());
                    if (m.TryGetProperty("hysteresis", out var hy)) set.Hysteresis = (int)Math.Round(hy.GetDouble());
                    if (m.TryGetProperty("source", out var src)) set.Source = src.GetString() ?? "cpu";
                    if (m.TryGetProperty("curve", out var cv) && cv.ValueKind == JsonValueKind.Array)
                        set.Curve = cv.EnumerateArray().Select(p => new FanPoint((int)Math.Round(p.GetProperty("temp").GetDouble()), (int)Math.Round(p.GetProperty("speed").GetDouble()))).ToList();
                    set.Sanitize();
                    settings.CaseFans.Channels = new Dictionary<string, CaseFanSetting>(settings.CaseFans.Channels) { [id] = set };
                    ScheduleSave();
                    PushCaseFans();
                    return true;
                }

                case "caseFanAll":
                {
                    // One setting copied to every channel.
                    string from = m.Str("id");
                    var src = settings.CaseFans.For(from);
                    var all = new Dictionary<string, CaseFanSetting>(settings.CaseFans.Channels);
                    foreach (var ch in caseChannels)
                    {
                        if (ch.Id == from) continue;
                        all[ch.Id] = new CaseFanSetting
                        {
                            Mode = src.Mode, Fixed = src.Fixed, Hysteresis = src.Hysteresis, Source = src.Source,
                            Curve = src.Curve.Select(p => new FanPoint(p.Temp, p.Speed)).ToList()
                        };
                    }
                    settings.CaseFans.Channels = all;
                    ScheduleSave();
                    PushCaseFans();
                    return true;
                }

                case "caseOverride":
                    SetCaseOverride(m.Str("value"));
                    return true;

                case "caseQuiet":
                    if (m.TryGetProperty("percent", out var qp)) settings.CaseFans.QuietPercent = (int)Math.Round(qp.GetDouble());
                    if (m.TryGetProperty("limit", out var ql)) settings.CaseFans.QuietLimit = (int)Math.Round(ql.GetDouble());
                    settings.CaseFans.Sanitize();
                    ScheduleSave();
                    PushCaseFans();
                    return true;

                case "trayItems":
                    settings.TrayItems = m.GetProperty("keys").EnumerateArray().Select(k => k.GetString() ?? "")
                        .Where(Metrics.IsKnown).Distinct().Take(12).ToList();
                    ScheduleSave();
                    PushState();
                    return true;

                case "openPawnIo":
                    OpenInBrowser(PawnIoPage);
                    return true;
            }
            return false;
        }

        /// <summary>normal, quiet or full. Picking the mode that's on (from the tray) goes back to normal.</summary>
        private void SetCaseOverride(string? value, bool toggle = false)
        {
            string v = value is CaseFanSettings.Quiet or CaseFanSettings.Full ? value : CaseFanSettings.Normal;
            if (toggle && settings.CaseFans.Override == v) v = CaseFanSettings.Normal;
            settings.CaseFans.Override = v;
            ScheduleSave();
            PushCaseFans();
            UpdateTray(null);
            Notice(v switch
            {
                CaseFanSettings.Quiet => $"Case fans: quiet ({settings.CaseFans.QuietPercent} %)",
                CaseFanSettings.Full => "Case fans: full speed",
                _ => "Case fans: back to their own settings"
            });
        }

        /// <summary>Opens a web page in the user's browser (not elevated, through Explorer).</summary>
        private static void OpenInBrowser(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + url + "\"") { UseShellExecute = false });
            }
            catch { /* no browser */ }
        }

        /// <summary>UI thread, each full sample: the readings pinned to the notification area.</summary>
        private void UpdateTraySensors(Sample s)
        {
            try { UpdateTraySensorsCore(s); }
            catch (Exception ex) { App.LogError(ex); }
        }

        private void UpdateTraySensorsCore(Sample s)
        {
            var keys = settings.TrayItems;
            if (keys.Count == 0)
            {
                traySensors?.Clear();
                return;
            }
            traySensors ??= new TraySensors(ShowFromTray, key =>
            {
                settings.TrayItems = settings.TrayItems.Where(k => k != key).ToList();
                ScheduleSave();
                PushState();
            });
            var values = Metrics.Values(s, keys);
            var items = new List<TraySensors.Item>();
            foreach (var k in keys)
            {
                var meta = Metrics.Find(k);
                values.TryGetValue(k, out var v);
                items.Add(new TraySensors.Item(k, meta?.Name ?? k, meta?.Short ?? k, meta?.Unit ?? "", meta?.Decimals ?? 0, v));
            }
            traySensors.Update(items, DarkMenu.Accent);
        }

        private void DisposeHardware()
        {
            try { traySensors?.Dispose(); } catch { /* exiting */ }
            traySensors = null;
            try { hardware.Dispose(); } catch { /* exiting */ }
        }
    }
}
