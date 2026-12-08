using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GpuClocksmith.Gpu;
using GpuClocksmith.Import;
using GpuClocksmith.Monitoring;
using GpuClocksmith.Osd;
using GpuClocksmith.Shell;
using Microsoft.Web.WebView2.Core;

namespace GpuClocksmith
{
    public partial class MainWindow : Window
    {
        private const string HostName = "gpuclocksmith.example";

        public static string AppVersion => typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        private const int HistoryLength = 300;

        private static readonly JsonSerializerOptions WebJson = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly AppSettings settings;
        private readonly object fanLock = new object();
        private readonly SystemStats system = new SystemStats();
        private readonly GpuCounters counters = new GpuCounters();
        private readonly SystemSensors sysSensors = new SystemSensors();
        private readonly Dictionary<string, VfCurve> curves = new Dictionary<string, VfCurve>();
        private NvApi? nvapi;
        private volatile string hwStatus = "";
        private volatile bool sensorsPageOpen;
        private readonly Dictionary<string, int?> clockLocks = new Dictionary<string, int?>();
        private readonly Dictionary<string, (TuneState state, DateTime at)> previousApplied = new Dictionary<string, (TuneState, DateTime)>();
        private System.Diagnostics.Eventing.Reader.EventLogWatcher? crashWatcher;
        private string? lastCrash;
        private readonly bool readOnlyStart;
        private readonly FrameMonitor frames = new FrameMonitor();
        private readonly CsvLogger logger = new CsvLogger();
        private readonly TrayIcon tray;
        private readonly DispatcherTimer saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        private readonly Queue<object> history = new Queue<object>();
        private readonly Dictionary<string, int> activeProfiles = new Dictionary<string, int>();
        private readonly bool isAdmin;

        /// <summary>Every GPU found, including ones turned off in Settings.</summary>
        private List<GpuEntry> allGpus = new List<GpuEntry>();
        /// <summary>The GPUs GPU Clocksmith works with (not ignored). Replaced, never changed in place: the sampler reads it.</summary>
        private volatile List<GpuEntry> gpus = new List<GpuEntry>();
        private string nvDriver = "";
        private volatile GpuEntry? selected;
        private string? nvmlError;
        private Hotkeys? hotkeys;
        private List<string> hotkeyFailures = new List<string>();
        private OverlayWindow? overlay;
        private Thread? sampler;
        private volatile bool stopping;
        private bool startupTaskEnabled;
        private string? lastError;
        private string? lastTip;
        private AbImportResult? pendingImport;
        private bool webReady;
        private bool exiting;
        private bool cleanedUp;

        public MainWindow(AppSettings settings, bool readOnlyStart = false)
        {
            this.settings = settings;
            this.readOnlyStart = readOnlyStart;
            InitializeComponent();
            // Open at 1400 × 920 so both columns fit without wrapping, but never larger than the screen.
            var wa = SystemParameters.WorkArea;
            Width = Math.Min(Width, wa.Width * 0.94);
            Height = Math.Min(Height, wa.Height * 0.94);
            MinWidth = Math.Min(MinWidth, Width);
            MinHeight = Math.Min(MinHeight, Height);
            Title = "GPU Clocksmith " + AppVersion;
            Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 32, 32, 32);
            if (File.Exists(TrayIcon.IconPath)) Icon = BitmapFrame.Create(new Uri(TrayIcon.IconPath));

            using (var id = WindowsIdentity.GetCurrent())
                isAdmin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);

            SourceInitialized += (_, _) => DarkTitleBar.Apply(this);
            // The native shell starts at once; the web view only when a page it still draws is opened.
            Loaded += (_, _) => InitShell();
            IsVisibleChanged += (_, _) => { if (IsVisible) PushHistory(); };
            InitResourceSaving();

            tray = new TrayIcon(ShowFromTray, LoadProfile, ResetToDefaults, ToggleOsd, ExitApp, TogglePerfRecording,
                                mode => Dispatcher.BeginInvoke(new Action(() => SetCaseOverride(mode, toggle: true))));
            saveTimer.Tick += (_, _) => { saveTimer.Stop(); settings.Save(); };

            InitPerf();
            hotkeys = new Hotkeys(this, OnHotkey);
            hotkeyFailures = hotkeys.Register(ActiveHotkeys());
            startupTaskEnabled = StartupTask.IsEnabled();

            OpenGpus();
            App.EmergencyRelease = () =>
            {
                lock (fanLock)
                    foreach (var g in gpus) ReleaseFans(g);
                hardware.ReleaseFans(300);
            };
            StartCrashGuard();
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            StartCommandListener();
            StartVerifier();

            frames.IsExcluded = name => settings.Osd.IsExcluded(name);
            frames.Pinned = settings.Osd.Track;
            frames.Start();
            if (settings.LogEnabled) logger.Open(settings.LogFolder);

            // Below normal: readings never compete with a game for a core (they're due once a second anyway).
            sampler = new Thread(SamplerLoop) { IsBackground = true, Name = "Sampler", Priority = ThreadPriority.BelowNormal };
            sampler.Start();
            UpdateTray(null);
        }

        // ---------- GPUs ----------

        private static string VendorAccent(string? vendor) => vendor switch
        {
            "nvidia" => "#76B900",
            "amd" => "#E8262E",
            "intel" => "#2B8CFF",
            _ => "#FF8C1A"
        };

        private string Accent => VendorAccent(selected?.Vendor);

        private void OpenGpus()
        {
            nvmlError = NvmlGpu.Init();
            allGpus = GpuCatalog.Build(nvmlError);
            foreach (var g in allGpus) g.Ignored = !settings.IsGpuOn(g, allGpus);
            gpus = allGpus.Where(g => !g.Ignored).ToList();

            foreach (var e in gpus.Where(g => g.Nvml != null)) PrepareGpu(e, startup: true);

            selected = PickSelected(settings.SelectedGpu);
            settings.SelectedGpu = selected?.Key ?? settings.SelectedGpu;
            ApplyAccent();
            settings.Save();
        }

        /// <summary>Gets an NVIDIA card ready: curve access, saved calibration, and startup or current settings.</summary>
        private void PrepareGpu(GpuEntry e, bool startup)
        {
            var n = e.Nvml!;
            if (nvapi == null)
            {
                nvapi = NvApi.Open();
                nvDriver = nvapi.Ready ? nvapi.DriverVersion() : "";
            }
            if (settings.MemScale.TryGetValue(n.Uuid, out double ms)) n.MemScale = ms;
            if (nvapi.Ready && !curves.ContainsKey(e.Key))
            {
                settings.VfCalibrations.TryGetValue(n.Uuid, out var cal);
                try
                {
                    var vf = VfCurve.Open(nvapi, n, nvDriver, cal);
                    if (vf != null)
                    {
                        curves[e.Key] = vf;
                        // Core/memory offsets NVML couldn't reach go through NVAPI P-states instead.
                        if (!n.Limits.CanCore || !n.Limits.CanMem) n.AttachFallback(vf.OffsetBackend());
                    }
                }
                catch { /* curve stays unavailable for this GPU */ }
            }

            // Remember the card's own temperature target before anything changes it.
            if (n.Limits.CanTemp && n.Uuid.Length > 0 && !settings.FactoryTempLimit.ContainsKey(n.Uuid))
                settings.FactoryTempLimit[n.Uuid] = n.Limits.TempDefault;

            var saved = settings.AppliedFor(e.Key);
            if (startup && settings.ApplyAtStartup && !readOnlyStart)
            {
                // A chosen startup profile loads on its own: on top of the card's defaults, not on top of
                // whatever was applied last. "Last applied settings" (0) restores the last apply.
                var p = settings.StartupProfile > 0 ? settings.Profiles[settings.StartupProfile - 1] : null;
                TuneState start;
                if (p != null)
                {
                    var baseState = saved.Clone();
                    baseState.Tune = n.Defaults(FactoryTemp(e));
                    baseState.FanMode = FanModes.Auto;
                    baseState.FanSync = true;
                    baseState.FanExtra = new List<FanSetting>();
                    start = p.MergeOnto(baseState);
                }
                else start = saved.Clone();
                ApplyTo(e, start, p != null ? settings.StartupProfile : 0, quiet: true, sync: false);
            }
            else
            {
                // Show what the driver is really set to. The fans stay on the card's own curve.
                saved.Tune = n.ReadCurrent(FactoryTemp(e));
                saved.FanMode = FanModes.Auto;
                saved.FanSync = true;
                lock (fanLock) e.Fan.Configure(FanModes.Auto, saved.FanFixed, saved.FanCurve, saved.FanHysteresis);
            }
        }

        /// <summary>
        /// The GPUs offered in the switcher: every card switched on in Settings → Graphics cards.
        /// Monitor-only cards are off until the user switches them on.
        /// </summary>
        private List<GpuEntry> Switchable() => gpus.ToList();

        private GpuEntry? PickSelected(string? key)
        {
            var sw = Switchable();
            return sw.FirstOrDefault(g => g.Key == key) ?? sw.FirstOrDefault();
        }

        /// <summary>
        /// Turns a GPU off (GPU Clocksmith stops reading, tuning and controlling its fans) or back on.
        /// Turning one off hands its fans back to the card and releases any clock or voltage lock first.
        /// Applied clock offsets stay on the card, as when GPU Clocksmith closes.
        /// </summary>
        private void SetGpuIgnored(string key, bool ignore)
        {
            var e = allGpus.FirstOrDefault(g => g.Key == key);
            if (e == null || e.Ignored == ignore) return;

            if (ignore)
            {
                settings.GpuEnabled[key] = false;
                e.Ignored = true;
                gpus = allGpus.Where(g => !g.Ignored).ToList();
                lock (fanLock) ReleaseFans(e);
                if (e.Nvml != null && clockLocks.TryGetValue(e.Key, out int? lk) && lk.HasValue)
                {
                    try { e.Nvml.SetClockLock(null, settings.AppliedFor(e.Key).Tune); } catch { /* best effort */ }
                }
                clockLocks.Remove(e.Key);
                boostLockMv.Remove(e.Key);
                if (curves.TryGetValue(e.Key, out var vf))
                {
                    try { if (vf.LockedMv.HasValue) vf.SetLock(null); } catch { /* best effort */ }
                }
                appliedThisSession.Remove(e.Key);
                if (memTestGpu == e.Key) memTestGpu = null;
            }
            else
            {
                settings.GpuEnabled[key] = true;
                e.Ignored = false;
                if (e.Nvml != null)
                {
                    try { PrepareGpu(e, startup: false); }
                    catch (Exception ex) { ShowError($"{e.Name}: {ex.Message}"); }
                }
                gpus = allGpus.Where(g => !g.Ignored).ToList();
            }

            var now = PickSelected(selected?.Key);
            if (now != selected)
            {
                selected = now;
                settings.SelectedGpu = now?.Key ?? settings.SelectedGpu;
                lock (history) history.Clear();
                ApplyAccent();
                PushHistory();
            }
            settings.Save();
            PushState();
            Notice(ignore ? $"{e.Name} is hidden and left alone" : $"{e.Name} is now in the GPU switcher");
        }

        private int? FactoryTemp(GpuEntry? e) =>
            e?.Nvml != null && settings.FactoryTempLimit.TryGetValue(e.Nvml.Uuid, out int t) ? t : (int?)null;

        private void SelectGpu(string key)
        {
            var g = Switchable().FirstOrDefault(x => x.Key == key);
            if (g == null || g == selected) return;
            selected = g;
            settings.SelectedGpu = g.Key;
            lock (history) history.Clear();
            ApplyAccent();
            ScheduleSave();
            PushState();
            PushHistory();
            Notice("Now showing " + g.Name);
        }

        private void NextGpu()
        {
            var sw = Switchable();
            if (sw.Count < 2) return;
            int i = selected == null ? -1 : sw.IndexOf(selected);
            SelectGpu(sw[(i + 1) % sw.Count].Key);
        }

        /// <summary>Brand colour of the selected GPU: tray ticks and the overlay (when set to match).</summary>
        private void ApplyAccent()
        {
            try { DarkMenu.Accent = System.Drawing.ColorTranslator.FromHtml(Accent); }
            catch { /* keep the old colour */ }
            ConfigureOverlay();
        }

        private void ApplyTo(GpuEntry e, TuneState st, int profileSlot, bool quiet = false, bool sync = true)
        {
            st.Sanitize();
            if (settings.AppliedByGpu.TryGetValue(e.Key, out var before))
                previousApplied[e.Key] = (before.Clone(), DateTime.Now);
            if (e.Nvml == null)
            {
                ShowError($"{e.Name} can be monitored, but GPU Clocksmith can only change clocks, power and fans on NVIDIA cards.");
                return;
            }

            var errors = new List<string>();
            curves.TryGetValue(e.Key, out var vf);
            bool vfReady = vf != null && vf.Status == VfStatus.Ready;
            bool wantCurve = st.Tune.UsesCurve;
            if (wantCurve && !vfReady)
                errors.Add("Custom curve: " + (vf == null ? "per-point curve editing isn't available on this card." : vf.Reason));

            // Order matters: clear old per-point offsets, then NVML (offsets, power, temperature, clock
            // limits), then the new per-point curve on top.
            if (!wantCurve && vfReady && vf!.Points.Any(p => p.DeltaMhz != 0))
            {
                string? err = vf.Apply(null, e.Nvml.Limits.CoreMin, e.Nvml.Limits.CoreMax);
                if (err != null) errors.Add("Curve reset: " + err);
            }
            errors.AddRange(e.Nvml.Apply(st.Tune));
            if (wantCurve && vfReady)
            {
                string? err = vf!.Apply(st.Tune.CurveDeltas, e.Nvml.Limits.CoreMin, e.Nvml.Limits.CoreMax);
                if (err != null) errors.Add("Custom curve: " + err);
            }
            if (st.Tune.VoltageBoost is int vb && vf != null && vf.CanVoltageBoost)
            {
                string? err = vf.SetVoltageBoost(vb);
                if (err != null) errors.Add("Voltage boost: " + err);
            }
            CalibrateMemory(e, vf, st.Tune);
            ConfigureFans(e, st);

            // A clock/boost lock the user set stays on across applies.
            if (boostLockMv.TryGetValue(e.Key, out int lockMv) && vf != null)
            {
                // A boost lock on a curve point: hold the same point on the new curve.
                string? err = vf.SetLock(lockMv);
                if (err != null) errors.Add("Clock lock: " + err);
            }
            else if (clockLocks.TryGetValue(e.Key, out int? lockMhz) && lockMhz.HasValue)
            {
                string? err = e.Nvml.SetClockLock(lockMhz, st.Tune);
                if (err != null) errors.Add("Clock lock: " + err);
            }

            settings.AppliedByGpu[e.Key] = st.Clone();
            activeProfiles[e.Key] = profileSlot;
            settings.Save();

            lastError = errors.Count > 0 ? string.Join("\n", errors) : null;
            NoteApplied(e, errors);
            if (!quiet)
            {
                if (errors.Count == 0)
                    Notice(profileSlot > 0 ? $"Profile {profileSlot} applied" : "Settings applied to the GPU");
                else
                    Notice("Some settings weren't applied", "error");
            }

            // Identical cards (same model and board) get the same settings.
            if (sync && settings.SyncSimilar)
                foreach (var o in gpus.Where(o => o != e && o.Nvml != null && o.DeviceId == e.DeviceId && o.Subsys == e.Subsys).ToList())
                    ApplyTo(o, st.Clone(), profileSlot, quiet: true, sync: false);
            PushState();
        }

        /// <summary>Linked fans run one controller; separate fans run one controller each.</summary>
        private void ConfigureFans(GpuEntry e, TuneState st)
        {
            lock (fanLock)
            {
                e.Fan.Configure(st.FanMode, st.FanFixed, st.FanCurve, st.FanHysteresis, st.FanStop, st.FanStopBelow);
                for (int i = 0; i < e.PerFan.Count; i++)
                {
                    var f = st.FanFor(i);
                    e.PerFan[i].Configure(f.Mode, f.Fixed, f.Curve, f.Hysteresis, st.FanStop, st.FanStopBelow);
                }
            }
        }

        private void ReleaseFans(GpuEntry g)
        {
            g.Fan.Release(g.Nvml);
            foreach (var f in g.PerFan) f.Release(g.Nvml);
        }

        /// <summary>Holds the core at one clock (null releases). Boost lock = the curve's peak.</summary>
        private void SetClockLock(GpuEntry e, int? mhz)
        {
            if (e.Nvml == null) { ShowError(NotTunableMessage()); return; }
            string? err = e.Nvml.SetClockLock(mhz, settings.AppliedFor(e.Key).Tune);
            if (err != null) { ShowError("Clock lock: " + err); return; }
            clockLocks[e.Key] = mhz;
            Notice(mhz.HasValue ? $"Core clock locked at {mhz} MHz" : "Clock lock released");
            PushState();
        }

        /// <summary>
        /// The highest clock the applied settings give: the top of the curve with the applied offset
        /// (per-point offsets when the V/F curve is on, the core offset when it's off), under any clock cap.
        /// </summary>
        private int PeakEffectiveClock(GpuEntry e)
        {
            var l = e.Nvml!.Limits;
            var t = settings.AppliedFor(e.Key).Tune;
            int peak;
            if (curves.TryGetValue(e.Key, out var vf) && vf.Points.Count > 0)
                peak = t.UsesCurve ? vf.Points.Max(p => p.StockMhz + p.DeltaMhz) : vf.Points.Max(p => p.StockMhz) + t.CoreOffset;
            else
                peak = (l.BoostClock > 0 ? l.BoostClock : l.ClockMax) + (t.UsesCurve ? 0 : t.CoreOffset);
            if (t.MaxClock > 0) peak = Math.Min(peak, t.MaxClock);
            return Math.Clamp(peak, l.ClockMin, Math.Max(l.ClockMax, peak));
        }

        private readonly Dictionary<string, int> boostLockMv = new Dictionary<string, int>();

        /// <summary>
        /// Boost lock. With the curve readable it holds the curve point that reaches the target clock (the
        /// same thing as Afterburner's L key), so the card stays at that voltage and its full clock. Without
        /// it, NVML's locked clocks are used. Off releases both.
        /// </summary>
        private void ToggleBoostLock(int? targetMhz = null)
        {
            var e = selected;
            if (e?.Nvml == null) return;
            curves.TryGetValue(e.Key, out var vf);
            if (targetMhz == null && clockLocks.TryGetValue(e.Key, out int? cur) && cur.HasValue)
            {
                ReleaseBoostLock(e, vf);
                return;
            }
            int target = targetMhz ?? PeakEffectiveClock(e);
            var t = settings.AppliedFor(e.Key).Tune;

            if (vf != null && vf.Status == VfStatus.Ready && vf.Points.Count > 0)
            {
                int extra = t.UsesCurve ? 0 : t.CoreOffset;
                var pts = vf.Points.OrderBy(p => p.Mv).ToList();
                var hit = pts.FirstOrDefault(p => p.StockMhz + (t.UsesCurve ? p.DeltaMhz : 0) + extra >= target - 8) ?? pts.Last();
                string? err = vf.SetLock(hit.Mv);
                if (err == null)
                {
                    int holds = Math.Min(hit.StockMhz + (t.UsesCurve ? hit.DeltaMhz : 0) + extra, t.MaxClock > 0 ? t.MaxClock : int.MaxValue);
                    // Any old NVML lock would hold the clock below the point, so clear it (the clock cap stays).
                    if (clockLocks.TryGetValue(e.Key, out int? old) && old.HasValue) e.Nvml.SetClockLock(null, t);
                    boostLockMv[e.Key] = hit.Mv;
                    clockLocks[e.Key] = holds;
                    Notice($"Boost locked: {hit.Mv} mV point, {holds} MHz");
                    PushState();
                    return;
                }
                // Fall through to NVML when the driver refuses the point lock.
            }
            SetClockLock(e, Math.Min(target, e.Nvml.Limits.ClockMax));
        }

        private void ReleaseBoostLock(GpuEntry e, VfCurve? vf)
        {
            if (boostLockMv.Remove(e.Key) && vf != null)
            {
                string? err = vf.SetLock(null);
                if (err != null) { ShowError("Boost lock: " + err); return; }
                clockLocks[e.Key] = null;
                Notice("Boost lock released");
                PushState();
                return;
            }
            SetClockLock(e, null);
        }

        // ---------- Crash guard, sleep and command line ----------

        /// <summary>
        /// Watches Windows' System log for display-driver crashes and resets (nvlddmkm 13/14/153,
        /// Display 4101). Within 30 minutes of an apply, GPU Clocksmith goes back to the settings before it.
        /// </summary>
        private void StartCrashGuard()
        {
            try
            {
                var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName,
                    "*[System[Provider[@Name='nvlddmkm' or @Name='Display']]]");
                crashWatcher = new System.Diagnostics.Eventing.Reader.EventLogWatcher(q);
                crashWatcher.EventRecordWritten += (_, a) =>
                {
                    try
                    {
                        var rec = a.EventRecord;
                        if (rec == null) return;
                        bool crash = (rec.ProviderName == "nvlddmkm" && (rec.Id == 13 || rec.Id == 14 || rec.Id == 153))
                                     || (rec.ProviderName == "Display" && rec.Id == 4101);
                        if (crash) Dispatcher.BeginInvoke(new Action(OnDriverCrash));
                    }
                    catch { /* malformed record */ }
                };
                crashWatcher.Enabled = true;
            }
            catch { crashWatcher = null; /* event log unavailable */ }
        }

        private DateTime lastCrashHandled = DateTime.MinValue;

        private void OnDriverCrash()
        {
            if (exiting || (DateTime.Now - lastCrashHandled).TotalSeconds < 20) return;
            lastCrashHandled = DateTime.Now;
            var reverted = new List<string>();
            if (settings.CrashGuard)
            {
                foreach (var g in gpus.Where(g => g.Nvml != null))
                {
                    if (!previousApplied.TryGetValue(g.Key, out var prev) || (DateTime.Now - prev.at).TotalMinutes > 30) continue;
                    clockLocks.Remove(g.Key);
                    ApplyTo(g, prev.state.Clone(), 0, quiet: true, sync: false);
                    previousApplied.Remove(g.Key);
                    reverted.Add(g.Name);
                }
            }
            else
            {
                // The driver reset may have dropped the settings: put the current ones back.
                foreach (var g in gpus.Where(g => g.Nvml != null)) ApplyTo(g, settings.AppliedFor(g.Key).Clone(), 0, quiet: true, sync: false);
            }
            lastCrash = reverted.Count > 0
                ? $"The display driver crashed or reset at {DateTime.Now:HH:mm}, shortly after new settings were applied. GPU Clocksmith went back to the previous settings on {string.Join(", ", reverted)}. The last settings were probably unstable."
                : $"The display driver crashed or reset at {DateTime.Now:HH:mm}. GPU Clocksmith re-applied your settings.";
            ShowError(lastCrash);
        }

        private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            // Boards drop a software fan duty when they sleep: write every case fan again on wake.
            if (e.Mode == Microsoft.Win32.PowerModes.Resume) hardware.RewriteAll();
            if (e.Mode != Microsoft.Win32.PowerModes.Resume || !settings.ReapplyOnResume) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    if (exiting) return;
                    foreach (var g in gpus.Where(g => g.Nvml != null && settings.AppliedByGpu.ContainsKey(g.Key)))
                        ApplyTo(g, settings.AppliedFor(g.Key).Clone(), activeProfiles.TryGetValue(g.Key, out int ap) ? ap : 0, quiet: true, sync: false);
                    Notice("Settings re-applied after sleep");
                };
                t.Start();
            }));
        }

        /// <summary>Commands from "GPUClocksmith.exe --apply-profile N" etc. while GPU Clocksmith is already running.</summary>
        private void StartCommandListener()
        {
            var ev = new EventWaitHandle(false, EventResetMode.AutoReset, App.CommandEventName);
            var t = new Thread(() =>
            {
                while (!stopping && ev.WaitOne())
                {
                    string cmd = "";
                    try { cmd = File.ReadAllText(App.CommandFile).Trim(); File.Delete(App.CommandFile); } catch { continue; }
                    Dispatcher.BeginInvoke(new Action(() => RunCommand(cmd)));
                }
            }) { IsBackground = true, Name = "Commands" };
            t.Start();
        }

        public void RunCommand(string cmd)
        {
            var parts = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return;
            switch (parts[0])
            {
                case "apply-profile":
                    if (parts.Length > 1 && int.TryParse(parts[1], out int slot)) LoadProfile(slot);
                    break;
                case "reset": ResetToDefaults(); break;
                case "boost-lock": ToggleBoostLock(); break;
                case "gpu":
                    if (parts.Length > 1 && int.TryParse(parts[1], out int gi) && Switchable() is var pickList && gi >= 1 && gi <= pickList.Count) SelectGpu(pickList[gi - 1].Key);
                    break;
                case "show": ShowFromTray(); break;
            }
        }

        /// <summary>
        /// Makes GPU Clocksmith's memory offset mean exactly what MSI Afterburner's does: after the first
        /// non-zero apply, NVIDIA's own P-state memory offset (the value Afterburner saves) is compared
        /// with what was asked for, and NVML's units are corrected if they differ (e.g. by ×2).
        /// </summary>
        private void CalibrateMemory(GpuEntry e, VfCurve? vf, TuneValues t)
        {
            var n = e.Nvml;
            if (n == null || vf == null || t.MemOffset == 0 || n.Uuid.Length == 0 || settings.MemScale.ContainsKey(n.Uuid)) return;
            var (_, memKhz) = vf.ReadPstateDeltas();
            if (memKhz == null || memKhz.Value == 0) return;
            double r = memKhz.Value / 1000.0 / t.MemOffset;              // Afterburner-MHz per GPU Clocksmith step
            double want = n.MemScale / r;
            double snapped = new[] { 0.5, 1.0, 2.0 }.OrderBy(x => Math.Abs(x - want)).First();
            if (Math.Abs(snapped - want) > snapped * 0.15) return;        // unclear: leave as is
            settings.MemScale[n.Uuid] = snapped;
            if (snapped != n.MemScale)
            {
                n.MemScale = snapped;
                n.Apply(t);                                               // re-apply with the right units
                Notice("Memory offset units matched to MSI Afterburner's");
            }
        }

        private void ResetToDefaults()
        {
            var e = selected;
            if (e?.Nvml == null) { ShowError(NotTunableMessage()); return; }
            var st = settings.AppliedFor(e.Key).Clone();
            st.Tune = e.Nvml.Defaults(FactoryTemp(e));
            st.FanMode = FanModes.Auto;
            st.FanSync = true;
            clockLocks.Remove(e.Key);
            ApplyTo(e, st, 0, quiet: true);
            if (lastError == null) Notice("Back to the card's default settings");
        }

        private void LoadProfile(int slot)
        {
            if (slot < 1 || slot > AppSettings.ProfileCount) return;
            var p = settings.Profiles[slot - 1];
            if (p == null)
            {
                Notice($"Profile {slot} is empty", "error");
                return;
            }
            var e = selected;
            if (e?.Nvml == null) { ShowError(NotTunableMessage()); return; }
            ApplyTo(e, p.MergeOnto(settings.AppliedFor(e.Key)), slot);
        }

        private string NotTunableMessage() =>
            selected == null ? (nvmlError ?? "No GPU was found.")
            : $"{selected.Name} can be monitored, but GPU Clocksmith can only change clocks, power and fans on NVIDIA cards.";

        // ---------- Sampling (background thread) ----------

        private void SamplerLoop()
        {
            var clock = Stopwatch.StartNew();
            long lastFull = -100000;
            GpuSnapshot? snap = null;
            double? cpu = null;
            (double usedMb, double totalMb)? ram = null;
            var extra = new Dictionary<string, double?>();
            var sharedExtra = new Dictionary<string, double?>();
            List<HwReading>? hw = null;

            while (!stopping)
            {
                long now = clock.ElapsedMilliseconds;
                bool full = now - lastFull >= settings.PollMs;
                var sel = selected;
                if (full)
                {
                    lastFull = now;
                    try { snap = sel == null ? null : ReadGpu(sel); }
                    catch { snap = null; }
                    cpu = system.CpuUsage();
                    ram = system.Memory();
                    extra = new Dictionary<string, double?>();
                    try { sysSensors.Read(extra); } catch { /* optional readings */ }
                    try { hw = ReadHardware(extra); }
                    catch { hw = null; }
                    if (snap != null && sel != null)
                    {
                        try { FillVoltageAndRpm(sel, snap, hw); }
                        catch { /* optional readings */ }
                    }
                    try { RunFans(sel, snap, hw); }
                    catch (Exception ex) { App.LogError(ex); }
                    try { RunCaseFans(hw, snap, extra); }
                    catch (Exception ex) { App.LogError(ex); }

                    // One finished, read-only copy per full sample (system sensors + hardware sensors), shared by
                    // every sample until the next full one instead of copied four times a second.
                    var holder = new Sample { Extra = new Dictionary<string, double?>(extra) };
                    if (hw != null) Metrics.AddHardware(hw, holder);
                    sharedExtra = holder.Extra;
                }

                // Between full samples only an overlay that's on screen and shows frame rates needs updates
                // (4 per second); everything else changes only with a full sample. Otherwise skip the tick
                // entirely and sleep until the next full sample.
                bool osdLive = overlayNeedsFrames;
                if (!full && !osdLive)
                {
                    Thread.Sleep((int)Math.Clamp(settings.PollMs - (clock.ElapsedMilliseconds - lastFull), 20, 250));
                    continue;
                }

                FrameStats? fs = null;
                try { fs = frames.Current(); } catch { /* capture restarting */ }

                var sample = new Sample
                {
                    Time = DateTime.Now,
                    Gpu = snap,
                    Cpu = cpu,
                    RamUsedMb = ram?.usedMb,
                    RamTotalMb = ram?.totalMb,
                    Frames = fs,
                    Extra = sharedExtra
                };
                bool isFull = full;
                var forGpu = sel;
                try { Dispatcher.BeginInvoke(new Action(() => OnSample(sample, isFull, forGpu))); }
                catch { return; } // dispatcher shut down

                Thread.Sleep(250);
            }
        }

        /// <summary>
        /// Core voltage and fan RPM, each from the first source that answers:
        /// voltage: NVAPI → system sensors (GPU Core Voltage) → estimate from the V/F curve and live clock;
        /// RPM: NVML per fan → system sensors (all GPU fans, e.g. 3 on a 3-fan card) → NVAPI tachometer.
        /// </summary>
        private void FillVoltageAndRpm(GpuEntry sel, GpuSnapshot snap, List<HwReading>? hw)
        {
            curves.TryGetValue(sel.Key, out var vf);
            var gpuHw = hw?.Where(r => IsThisGpuGroup(r.Group, sel)).ToList();

            if (vf != null && vf.ReadVoltageMv() is double mv) { snap.VoltageMv = mv; snap.VoltageSource = "NVAPI"; }
            else if (gpuHw?.FirstOrDefault(r => r.Unit.Trim() == "V" && r.Name.Contains("Core Voltage", StringComparison.OrdinalIgnoreCase)) is HwReading hv
                     && hv.Value > 0.4 && hv.Value < 1.3)
            { snap.VoltageMv = Math.Round(hv.Value * 1000, 1); snap.VoltageSource = "system sensors"; }
            else if (vf != null && snap.CoreClock is double clk)
            {
                var t = settings.AppliedFor(sel.Key).Tune;
                if (vf.EstimateVoltageMv(clk, t.UsesCurve ? 0 : (snap.CoreOffset ?? t.CoreOffset)) is int est)
                { snap.VoltageMv = est; snap.VoltageSource = "estimate"; }
            }

            // The system sensors see every fan, including fans that share a control channel.
            var hwFans = gpuHw?.Where(r => r.Unit.Trim().Equals("RPM", StringComparison.OrdinalIgnoreCase) && r.Value >= 0 && r.Value < 20000)
                              .Select(r => Math.Round(r.Value)).ToList();
            if (hwFans != null && hwFans.Count > (snap.FanRpms?.Count ?? 0))
            {
                snap.FanRpms = hwFans;
                snap.FanRpm = hwFans[0];
                snap.FanRpmSource = "system sensors";
            }
            if (snap.FanRpm == null && vf != null && vf.ReadFanRpm() is uint rpm)
            {
                snap.FanRpm = rpm;
                snap.FanRpms = new List<double> { rpm };
                snap.FanRpmSource = "NVAPI";
            }
        }

        /// <summary>System sensor groups for GPUs are named like "GPU: NVIDIA GeForce RTX 4080 SUPER".</summary>
        private bool IsThisGpuGroup(string group, GpuEntry sel)
        {
            if (!group.StartsWith("GPU", StringComparison.OrdinalIgnoreCase)) return false;
            if (allGpus.Count(g => !g.Integrated) <= 1) return true;
            string model = sel.Name.Replace("NVIDIA", "").Replace("GeForce", "").Trim();
            return model.Length > 0 && group.Contains(model, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>NVIDIA through NVML; AMD, Intel and others through Windows' own GPU counters.</summary>
        private GpuSnapshot ReadGpu(GpuEntry e)
        {
            if (e.Nvml != null) return e.Nvml.Read();

            var s = new GpuSnapshot();
            if (e.Wddm == null) return s;
            var all = counters.Read();
            if (all.TryGetValue(e.Wddm.LuidKey, out var r))
            {
                s.Usage = r.Usage;
                s.VramUsedMb = e.Integrated ? r.SharedMb + (r.DedicatedMb ?? 0) : r.DedicatedMb;
            }
            s.VramTotalMb = e.Integrated
                ? Math.Round((e.Wddm.SharedBytes + e.Wddm.DedicatedBytes) / 1048576.0)
                : Math.Round(e.Wddm.DedicatedBytes / 1048576.0);
            var p = Wddm.ReadPerf(e.Wddm);
            if (p != null)
            {
                s.Temp = p.Temp;
                s.CoreClock = p.CoreClock;
                s.MemClock = p.MemClock;
                s.PowerPct = p.PowerPct;
            }
            return s;
        }

        /// <summary>Every NVIDIA card's fan mode keeps running, not just the one on screen.</summary>
        private void RunFans(GpuEntry? sel, GpuSnapshot? snap, List<HwReading>? hw = null)
        {
            foreach (var g in gpus)
            {
                if (g.Nvml == null || g.Ignored) continue;
                double? temp = g == sel ? snap?.Temp : g.Nvml.ReadTemp();
                // The hottest of this card's sensors (hot spot, memory junction…) for the fan stop safety.
                double? hottest = null;
                if (hw != null)
                    foreach (var r in hw)
                        if (r.Type == 1 && r.Value > 0 && r.Value < 150 && IsThisGpuGroup(r.Group, g))
                            hottest = Math.Max(hottest ?? double.MinValue, r.Value);
                bool linked = !settings.AppliedByGpu.TryGetValue(g.Key, out var st) || st.FanSync || g.PerFan.Count < 2;
                string? err = null;
                lock (fanLock)
                {
                    if (g.Ignored) continue; // turned off while this loop ran: its fans were just released
                    if (linked) err = g.Fan.Tick(g.Nvml, temp, hottest);
                    else foreach (var f in g.PerFan) err = f.Tick(g.Nvml, temp, hottest) ?? err;
                }
                if (err != null)
                {
                    string msg = gpus.Count(x => x.Nvml != null) > 1 ? $"{g.Name}: {err}" : err;
                    Dispatcher.BeginInvoke(new Action(() => ShowError(msg)));
                }
            }
        }

        private void OnSample(Sample s, bool full, GpuEntry? forGpu)
        {
            if (exiting || forGpu != selected) return;

            if (full)
            {
                var values = Metrics.Values(s, UsedExtraKeys());
                var entry = new
                {
                    t = new DateTimeOffset(s.Time).ToUnixTimeMilliseconds(),
                    values
                };
                lock (history)
                {
                    history.Enqueue(entry);
                    while (history.Count > HistoryLength) history.Dequeue();
                }

                if (perf != null) RecordPerf(values, s, forGpu);

                if (settings.LogEnabled)
                {
                    logger.Write(s);
                    if (logger.Error != null)
                    {
                        settings.LogEnabled = false;
                        ShowError(logger.Error);
                    }
                }

                UpdateTray(s);
                UpdateTraySensors(s);

                // Nothing is sent to a page nobody can see: it would only wake it up to draw.
                if (UiReady && IsVisible && WindowState != WindowState.Minimized)
                {
                    int? commanded = null;
                    bool fanStopped = false;
                    if (forGpu != null)
                        lock (fanLock)
                        {
                            commanded = forGpu.Fan.Commanded ?? forGpu.PerFan.FirstOrDefault()?.Commanded;
                            fanStopped = forGpu.Fan.Stopped || forGpu.PerFan.Any(f => f.Stopped);
                        }
                    Post(new
                    {
                        type = "sample",
                        entry.t,
                        values,
                        limits = s.Gpu?.Limits ?? new List<string>(),
                        pstate = s.Gpu?.PState,
                        coreOffset = s.Gpu?.CoreOffset,
                        memOffset = s.Gpu?.MemOffset,
                        tempLimit = s.Gpu?.TempLimit,
                        powerLimitW = s.Gpu?.PowerLimitW,
                        vramTotal = s.Gpu?.VramTotalMb,
                        ramTotal = s.RamTotalMb,
                        fanTarget = s.Gpu?.FanTarget,
                        fanCommanded = commanded,
                        fanStopped,
                        voltageSource = s.Gpu?.VoltageSource,
                        fanRpms = s.Gpu?.FanRpms,
                        fanRpmSource = s.Gpu?.FanRpmSource,
                        game = s.Frames == null ? null : new { name = s.Frames.ProcessName, fps = s.Frames.Fps },
                        apps = SafeLiveApps()
                    });
                    if (sensorsPageOpen) PushSensors(s);
                    if (caseFansPageOpen) PushCaseFans();
                }
            }

            UpdateOverlay(s);
        }

        private List<string> SafeLiveApps()
        {
            try { return frames.LiveApps(); } catch { return new List<string>(); }
        }

        /// <summary>Hardware sensor keys in use by the overlay, graphs or tray (only those are sent and logged).</summary>
        private List<string> UsedExtraKeys() =>
            settings.Osd.Items.Concat(settings.Graphs).Concat(settings.TrayItems).Where(k => k.StartsWith("hw:", StringComparison.Ordinal)).Distinct().ToList();

        private void PushSensors(Sample s)
        {
            var groups = Metrics.All.Select(m => new { m.Group, m.Key, m.Name, m.Short, m.Unit, m.Decimals, Value = m.Get(s) })
                .Concat(Metrics.DynamicMetrics.Where(m => s.Extra.ContainsKey(m.Key))
                    .Select(m => new { m.Group, m.Key, m.Name, m.Short, m.Unit, m.Decimals, Value = s.X(m.Key) }))
                .GroupBy(x => x.Group)
                .Select(g => new
                {
                    name = g.Key,
                    items = g.Select(x => new { key = x.Key, name = x.Name, shortName = x.Short, unit = x.Unit, decimals = x.Decimals, value = x.Value })
                });
            Post(new { type = "sensors", status = hwStatus, groups });
        }

        // ---------- On-screen display ----------

        /// <summary>Set on the UI thread, read by the sampler: the overlay is on screen and shows frame-rate items.</summary>
        private volatile bool overlayNeedsFrames;

        private static readonly HashSet<string> FrameItems = new HashSet<string> { "fps", "frametime", "low1", "low01", "fpsPerWatt" };

        private void UpdateOverlay(Sample s)
        {
            var o = settings.Osd;
            bool show = o.Enabled && o.Items.Count > 0 && (!o.OnlyInGames || s.Frames != null);
            overlayNeedsFrames = show && (o.Graph || o.Items.Any(FrameItems.Contains));
            if (!show)
            {
                overlay?.HideOverlay();
                return;
            }

            if (overlay == null)
            {
                overlay = new OverlayWindow(o.CompatibleWindow);
                overlay.Moved += (x, y) =>
                {
                    settings.Osd.FloatX = Math.Round(x);
                    settings.Osd.FloatY = Math.Round(y);
                    ScheduleSave();
                };
                ConfigureOverlay();
            }

            var lines = new List<OsdLine>();
            foreach (var key in o.Items)
            {
                var m = Metrics.Find(key);
                if (m == null) continue;
                lines.Add(new OsdLine(m.Short, m.Format(m.Get(s)), m.Unit));
            }
            overlay.Render(lines, o.Graph ? s.Frames?.RecentFrameTimes : null);
            overlay.ShowOverlay();
        }

        private void ConfigureOverlay()
        {
            var o = settings.Osd;
            string accent = o.Accent == "auto" ? Accent : o.Accent;
            // The window kind is fixed when it's created: switch by closing it; the next reading makes a new one.
            if (overlay != null && overlay.Compatible != o.CompatibleWindow)
            {
                overlay.HideOverlay();
                overlay.Close();
                overlay = null;
            }
            overlay?.Configure(o.Corner, o.OffsetX, o.OffsetY, o.Scale, o.Opacity, accent, o.Graph, o.HideFromCapture,
                               o.Mode, o.Locked, o.FloatX, o.FloatY);
            frames.Pinned = o.Track;
        }

        private void ToggleOsd()
        {
            settings.Osd.Enabled = !settings.Osd.Enabled;
            ScheduleSave();
            PushState();
            UpdateTray(null);
        }

        private void OnHotkey(string name)
        {
            if (name == "osd") ToggleOsd();
            else if (name == "reset") ResetToDefaults();
            else if (name == "nextGpu") NextGpu();
            else if (name == "boostLock") ToggleBoostLock();
            else if (name == "perfRecord") TogglePerfRecording();
            else if (name == "curve")
            {
                ShowFromTray();
                OpenCurveEditor();
            }
            else if (name.StartsWith("profile", StringComparison.Ordinal) && int.TryParse(name.Substring(7), out int slot)) LoadProfile(slot);
        }

        // ---------- Voltage/frequency curve diagnostic (read-only) ----------

        private bool probeRunning;

        private void RunProbe()
        {
            if (probeRunning) return;
            probeRunning = true;
            string version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
            var list = gpus.ToList();
            Task.Run(() =>
            {
                ProbeSummary result;
                try
                {
                    result = NvApiProbe.Run(version, (device, subsys) =>
                    {
                        var e = list.FirstOrDefault(x => x.Nvml != null && x.Nvml.PciDevice == device && x.Nvml.PciSubsys == subsys)
                                ?? list.FirstOrDefault(x => x.Nvml != null && x.Nvml.PciDevice == device);
                        if (e?.Nvml == null) return null;
                        var snap = e.Nvml.Read();
                        return (snap.CoreOffset, snap.CoreClock);
                    });
                }
                catch (Exception ex)
                {
                    result = new ProbeSummary { Error = "The diagnostic stopped: " + ex.Message };
                }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    probeRunning = false;
                    Post(new { type = "probeResult", reportPath = result.ReportPath, error = result.Error, gpus = result.Gpus });
                }));
            });
        }

        // ---------- MSI Afterburner import ----------

        private void PreviewImport(string? chosenFile)
        {
            var e = selected;
            if (e?.Nvml == null) { ShowError(NotTunableMessage()); return; }

            string? folder = AfterburnerImport.FindInstallFolder();
            string? file = chosenFile;
            var candidates = new List<string>();
            if (file == null)
            {
                if (folder == null)
                {
                    Post(new { type = "importMissing", reason = "MSI Afterburner isn't installed in its usual folder. Choose its profile file (Profiles\\VEN_….cfg) yourself." });
                    return;
                }
                file = AfterburnerImport.FindProfileFile(folder, e, out candidates);
                if (file == null)
                {
                    Post(new { type = "importMissing", reason = $"No Afterburner profile matches {e.Name}. Choose the right file in Afterburner's Profiles folder." });
                    return;
                }
            }

            string? mainCfg = null;
            string? dir = Path.GetDirectoryName(file);
            foreach (var c in new[] { folder, dir == null ? null : Path.GetDirectoryName(dir) })
            {
                if (c == null) continue;
                string m = Path.Combine(c, "MSIAfterburner.cfg");
                if (File.Exists(m)) { mainCfg = m; break; }
            }

            try
            {
                var r = AfterburnerImport.Read(file, mainCfg, settings.AppliedFor(e.Key), FactoryTemp(e), e.Nvml.Limits);
                r.Candidates = candidates;
                pendingImport = r;
                bool anything = r.Startup != null || r.Profiles.Any(p => p != null);
                Post(new
                {
                    type = "importPreview",
                    file = r.ProfileFile,
                    mainConfig = r.MainConfig,
                    gpu = e.Name,
                    startup = r.Startup,
                    profiles = r.Profiles.Select(p => p?.State),
                    fanCurve = r.FanCurve,
                    notes = r.Notes,
                    empty = !anything
                });
            }
            catch (Exception ex)
            {
                pendingImport = null;
                Post(new { type = "importMissing", reason = "Couldn't read that file: " + ex.Message });
            }
        }

        private void ConfirmImport(bool applyNow, bool applyAtStartup)
        {
            var r = pendingImport;
            var e = selected;
            pendingImport = null;
            if (r == null || e?.Nvml == null) return;

            int count = 0;
            for (int i = 0; i < AppSettings.ProfileCount; i++)
            {
                if (r.Profiles[i] == null) continue;
                settings.Profiles[i] = r.Profiles[i];
                count++;
            }
            if (r.Startup != null)
            {
                settings.AppliedByGpu[e.Key] = r.Startup.Clone();
                if (applyAtStartup)
                {
                    settings.ApplyAtStartup = true;
                    settings.StartupProfile = 0;
                }
            }
            settings.Save();

            if (applyNow && r.Startup != null) ApplyTo(e, r.Startup.Clone(), 0, quiet: true);
            Notice(count > 0 || r.Startup != null
                ? $"Imported from Afterburner: {count} profile{(count == 1 ? "" : "s")}" + (r.Startup != null ? " and startup settings" : "")
                : "Nothing to import");
            PushState();
        }

        // ---------- Web UI ----------

        private Task? webInit;

        /// <summary>Starts the web view once; later calls share the same start-up.</summary>
        private Task InitWebAsync() => webInit ??= InitWebCoreAsync();

        private async Task InitWebCoreAsync()
        {
            if (Web.CoreWebView2 != null) return;
            try
            {
                // Fewer helper processes: no spare renderer and none of Edge's own pop-up UI processes.
                var options = new CoreWebView2EnvironmentOptions("--disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection,SpareRendererForSitePerProcess");
                var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppSettings.Folder, "WebView2"), options);
                await Web.EnsureCoreWebView2Async(env);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "GPU Clocksmith needs the Microsoft Edge WebView2 Runtime (built into Windows 11).\n\n" + ex.Message,
                    "GPU Clocksmith", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var core = Web.CoreWebView2;
            if (core == null) return;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
#if !DEBUG
            core.Settings.AreDevToolsEnabled = false;
#endif
            core.SetVirtualHostNameToFolderMapping(HostName, Path.Combine(AppContext.BaseDirectory, "wwwroot"),
                CoreWebView2HostResourceAccessKind.DenyCors);
            core.WebMessageReceived += OnWebMessage;
            // Embedded: the page hides its own sidebar (the native one is used) and hands pages that are now
            // native back to the shell.
            core.Navigate($"https://{HostName}/index.html?embed=1&native={string.Join(",", NativePages)}");
        }

        private static int Int(JsonElement e) => (int)Math.Round(e.GetDouble());

        private static TuneState ReadState(JsonElement m) => new TuneState
        {
            Tune = new TuneValues
            {
                CoreOffset = Int(m.GetProperty("core")),
                MemOffset = Int(m.GetProperty("mem")),
                PowerPct = Int(m.GetProperty("power")),
                PowerW = m.TryGetProperty("powerW", out var pw) && pw.ValueKind == JsonValueKind.Number ? Int(pw) : 0,
                CurveEnabled = !m.TryGetProperty("curveOn", out var con) || con.ValueKind != JsonValueKind.False,
                TempLimit = Int(m.GetProperty("temp")),
                MaxClock = m.TryGetProperty("maxClock", out var mx) ? Int(mx) : 0,
                MinClock = m.TryGetProperty("minClock", out var mn) ? Int(mn) : 0,
                CurveDeltas = m.TryGetProperty("curve", out var cv) && cv.ValueKind == JsonValueKind.Array
                    ? cv.EnumerateArray().Select(p => new CurveDelta(Int(p.GetProperty("mv")), Int(p.GetProperty("mhz")))).ToList()
                    : null,
                VoltageBoost = m.TryGetProperty("voltageBoost", out var vb) && vb.ValueKind == JsonValueKind.Number ? Int(vb) : (int?)null,
                MemMaxClock = m.TryGetProperty("memMaxClock", out var mmx) ? Int(mmx) : 0,
                MemMinClock = m.TryGetProperty("memMinClock", out var mmn) ? Int(mmn) : 0
            },
            FanSync = !m.TryGetProperty("fanSync", out var fsy) || fsy.ValueKind != JsonValueKind.False,
            FanExtra = m.TryGetProperty("fanExtra", out var fx) && fx.ValueKind == JsonValueKind.Array
                ? fx.EnumerateArray().Select(f => new FanSetting
                {
                    Mode = f.GetProperty("mode").GetString() ?? FanModes.Auto,
                    Fixed = Int(f.GetProperty("fixed")),
                    Curve = f.GetProperty("curve").EnumerateArray().Select(p => new FanPoint(Int(p.GetProperty("temp")), Int(p.GetProperty("speed")))).ToList(),
                    Hysteresis = Int(f.GetProperty("hysteresis"))
                }).ToList()
                : new List<FanSetting>(),
            FanMode = m.GetProperty("fanMode").GetString() ?? FanModes.Auto,
            FanFixed = Int(m.GetProperty("fanFixed")),
            FanCurve = m.GetProperty("fanCurve").EnumerateArray()
                        .Select(p => new FanPoint(Int(p.GetProperty("temp")), Int(p.GetProperty("speed"))))
                        .ToList(),
            FanHysteresis = Int(m.GetProperty("hysteresis")),
            FanStop = m.TryGetProperty("fanStop", out var fst) && fst.ValueKind == JsonValueKind.True,
            FanStopBelow = m.TryGetProperty("fanStopBelow", out var fsb) && fsb.ValueKind == JsonValueKind.Number ? Int(fsb) : 30
        };

        private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e) => HandleMessage(e.WebMessageAsJson);

        /// <summary>Every request from either front end (web page or native shell) lands here.</summary>
        private void HandleMessage(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var m = doc.RootElement;
                string type = m.GetProperty("type").GetString() ?? "";
                if (HandleHardwareMessage(type, m)) return;
                switch (type)
                {
                    case "ready":
                        webReady = true;
                        PushState();
                        PushHistory();
                        OnWebReady();
                        return;

                    case "navigate":
                        // A link inside a web page that points to a page that is native now.
                        ShowPage(m.GetProperty("page").GetString() ?? "tune");
                        return;

                    case "apply":
                        if (selected?.Nvml == null) { ShowError(NotTunableMessage()); return; }
                        ApplyTo(selected, ReadState(m), 0);
                        return;

                    case "reset":
                        ResetToDefaults();
                        return;

                    case "loadProfile":
                        LoadProfile(Int(m.GetProperty("slot")));
                        return;

                    case "saveProfile":
                    {
                        int slot = Int(m.GetProperty("slot"));
                        if (slot < 1 || slot > AppSettings.ProfileCount) return;
                        var st = ReadState(m);
                        st.Sanitize();
                        string name = m.TryGetProperty("name", out var n) ? (n.GetString() ?? "").Trim() : "";
                        if (name.Length > 24) name = name.Substring(0, 24);
                        List<string>? sections = m.TryGetProperty("sections", out var sec) && sec.ValueKind == JsonValueKind.Array
                            ? sec.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => Profile.AllSections.Contains(x)).Distinct().ToList()
                            : null;
                        if (sections != null && sections.Count == Profile.AllSections.Length) sections = null;
                        settings.Profiles[slot - 1] = new Profile { Name = name, State = st, Sections = sections };
                        Notice($"Saved to profile {slot}");
                        PushState();
                        break;
                    }

                    case "clearProfile":
                    {
                        int slot = Int(m.GetProperty("slot"));
                        if (slot < 1 || slot > AppSettings.ProfileCount) return;
                        settings.Profiles[slot - 1] = null;
                        foreach (var k in activeProfiles.Where(kv => kv.Value == slot).Select(kv => kv.Key).ToList()) activeProfiles[k] = 0;
                        if (settings.StartupProfile == slot) settings.StartupProfile = 0;
                        PushState();
                        break;
                    }

                    case "applyAtStartup":
                        settings.ApplyAtStartup = m.GetProperty("value").GetBoolean();
                        PushState();
                        break;

                    case "startupProfile":
                        settings.StartupProfile = Math.Clamp(Int(m.GetProperty("value")), 0, AppSettings.ProfileCount);
                        PushState();
                        break;

                    case "gpu":
                        SelectGpu(m.GetProperty("key").GetString() ?? "");
                        return;

                    case "ignoreGpu":
                        SetGpuIgnored(m.GetProperty("key").GetString() ?? "", m.GetProperty("value").GetBoolean());
                        return;

                    case "osd":
                    {
                        var o = JsonSerializer.Deserialize<OsdSettings>(m.GetProperty("value").GetRawText(), WebJson);
                        if (o == null) return;
                        o.Sanitize();
                        settings.Osd = o;
                        ConfigureOverlay();
                        UpdateTray(null);
                        PushState();
                        break;
                    }

                    case "hotkey":
                    {
                        string id = m.GetProperty("id").GetString() ?? "";
                        if (!AppSettings.HotkeyIds.Contains(id)) return;
                        var hk = new HotkeySetting
                        {
                            Mods = (uint)Int(m.GetProperty("mods")),
                            Key = (uint)Int(m.GetProperty("key")),
                            Text = m.GetProperty("text").GetString() ?? ""
                        };
                        if (hk.Key == 0) hk = new HotkeySetting();
                        // A key combination can only do one thing.
                        if (hk.Key != 0)
                            foreach (var other in settings.Hotkeys.Where(kv => kv.Key != id && kv.Value.Key == hk.Key && kv.Value.Mods == hk.Mods).ToList())
                                settings.Hotkeys[other.Key] = new HotkeySetting();
                        settings.Hotkeys[id] = hk;
                        hotkeyFailures = hotkeys?.Register(ActiveHotkeys()) ?? new List<string>();
                        PushState();
                        break;
                    }

                    case "vfSelfTest":
                    {
                        var e2 = selected;
                        if (e2?.Nvml == null || !curves.TryGetValue(e2.Key, out var vf)) { ShowError("Per-point curve editing isn't available on this GPU."); return; }
                        string? err = vf.SelfTest();
                        if (err == null && vf.Calibration != null)
                        {
                            settings.VfCalibrations[e2.Nvml.Uuid] = vf.Calibration;
                            settings.Save();
                            Notice("Self-test passed: per-point curve editing is on for this card");
                        }
                        else ShowError("Curve self-test: " + err);
                        PushState();
                        return;
                    }

                    case "vfLock":
                    {
                        var e2 = selected;
                        if (e2 == null || !curves.TryGetValue(e2.Key, out var vf)) return;
                        int? mv = m.TryGetProperty("mv", out var mvEl) && mvEl.ValueKind == JsonValueKind.Number ? Int(mvEl) : (int?)null;
                        string? err = vf.SetLock(mv);
                        if (err != null) ShowError("Voltage lock: " + err);
                        else Notice(mv.HasValue ? $"Locked at {mv} mV" : "Voltage lock released");
                        PushState();
                        return;
                    }

                    case "clockLock":
                        if (selected != null)
                            SetClockLock(selected, m.TryGetProperty("mhz", out var cl) && cl.ValueKind == JsonValueKind.Number ? Int(cl) : (int?)null);
                        return;

                    case "boostLock":
                        if (m.TryGetProperty("mhz", out var blm) && blm.ValueKind == JsonValueKind.Number) ToggleBoostLock(Int(blm));
                        else ToggleBoostLock();
                        return;

                    case "syncSimilar":
                        settings.SyncSimilar = m.GetProperty("value").GetBoolean();
                        PushState();
                        break;

                    case "reapplyOnResume":
                        settings.ReapplyOnResume = m.GetProperty("value").GetBoolean();
                        PushState();
                        break;

                    case "crashGuard":
                        settings.CrashGuard = m.GetProperty("value").GetBoolean();
                        PushState();
                        break;

                    case "startupDelay":
                        settings.StartupDelaySec = Math.Clamp(Int(m.GetProperty("value")), 0, 300);
                        if (startupTaskEnabled)
                        {
                            string? terr = StartupTask.Set(true, settings.StartupDelaySec);
                            if (terr != null) lastError = terr;
                        }
                        PushState();
                        break;

                    case "vfRefresh":
                        if (selected != null && curves.TryGetValue(selected.Key, out var vfr)) vfr.Refresh();
                        PushState();
                        return;

                    case "graphs":
                        settings.Graphs = m.GetProperty("keys").EnumerateArray().Select(k => k.GetString() ?? "").Where(Metrics.IsKnown).Distinct().Take(64).ToList();
                        PushState();
                        break;


                    case "sensorsPage":
                        sensorsPageOpen = m.GetProperty("open").GetBoolean();
                        return;

                    case "runProbe":
                        RunProbe();
                        return;

                    case "openProbe":
                    {
                        string path = m.GetProperty("path").GetString() ?? "";
                        if (File.Exists(path) && Path.GetDirectoryName(Path.GetFullPath(path)) == Path.GetFullPath(AppSettings.Folder))
                            Process.Start(new ProcessStartInfo("notepad.exe", "\"" + path + "\"") { UseShellExecute = true });
                        return;
                    }

                    case "abImport":
                        PreviewImport(null);
                        return;

                    case "abImportFile":
                    {
                        var dlg = new Microsoft.Win32.OpenFileDialog
                        {
                            Title = "MSI Afterburner profile for this GPU",
                            Filter = "Afterburner profile (VEN_*.cfg)|VEN_*.cfg|All .cfg files|*.cfg",
                            InitialDirectory = AfterburnerImport.FindInstallFolder() is string f ? Path.Combine(f, "Profiles") : ""
                        };
                        if (dlg.ShowDialog(this) == true) PreviewImport(dlg.FileName);
                        return;
                    }

                    case "abImportConfirm":
                        ConfirmImport(m.GetProperty("applyNow").GetBoolean(), m.GetProperty("applyAtStartup").GetBoolean());
                        break;

                    case "abImportCancel":
                        pendingImport = null;
                        return;

                    case "logging":
                        settings.LogEnabled = m.GetProperty("value").GetBoolean();
                        if (settings.LogEnabled)
                        {
                            logger.Open(settings.LogFolder);
                            if (logger.Error != null) { settings.LogEnabled = false; lastError = logger.Error; }
                        }
                        else logger.Close();
                        PushState();
                        break;

                    case "chooseLogFolder":
                    {
                        var dlg = new Microsoft.Win32.OpenFolderDialog
                        {
                            Title = "Folder for GPU Clocksmith logs",
                            InitialDirectory = Directory.Exists(settings.LogFolder) ? settings.LogFolder : AppSettings.DefaultLogFolder
                        };
                        if (dlg.ShowDialog(this) == true)
                        {
                            settings.LogFolder = dlg.FolderName;
                            if (settings.LogEnabled) logger.Open(settings.LogFolder);
                        }
                        PushState();
                        break;
                    }

                    case "openLogFolder":
                        Directory.CreateDirectory(settings.LogFolder);
                        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + settings.LogFolder + "\"") { UseShellExecute = true });
                        return;

                    case "perfEnabled":
                    case "perfToggle":
                    case "perfCompare":
                    case "perfDiscard":
                        OnPerfMessage(type, m);
                        return;

                    case "memTestStart":
                    case "memTestOffset":
                    case "memTestEnd":
                    case "memTestSave":
                    case "memTestClear":
                        OnMemTestMessage(type, m);
                        return;

                    case "verifyNow":
                        VerifyAll(allowReapply: false);
                        break;

                    case "verifySettings":
                        if (m.TryGetProperty("intervalSec", out var vi))
                        {
                            int secs = Int(vi);
                            settings.VerifyIntervalSec = secs <= 0 ? 0 : Math.Clamp(secs, 5, 3600);
                        }
                        if (m.TryGetProperty("autoReapply", out var ar)) settings.AutoReapply = ar.GetBoolean();
                        ScheduleNextVerify();
                        ScheduleSave();
                        PushState();
                        break;

                    case "reapply":
                        if (selected?.Nvml != null)
                        {
                            ApplyTo(selected, settings.AppliedFor(selected.Key).Clone(),
                                activeProfiles.TryGetValue(selected.Key, out int rap) ? rap : 0);
                        }
                        break;

                    case "pollMs":
                        settings.PollMs = Math.Clamp(Int(m.GetProperty("value")), 250, 5000);
                        PushState();
                        break;

                    case "startWithWindows":
                    {
                        string? err = StartupTask.Set(m.GetProperty("value").GetBoolean(), settings.StartupDelaySec);
                        startupTaskEnabled = StartupTask.IsEnabled();
                        if (err != null) lastError = err;
                        PushState();
                        return;
                    }

                    case "startMinimized":
                        settings.StartMinimized = m.GetProperty("value").GetBoolean();
                        PushState();
                        break;

                    case "closeToTray":
                        settings.CloseToTray = m.GetProperty("value").GetBoolean();
                        PushState();
                        break;

                    case "restartFrameCapture":
                        frames.Stop();
                        frames.Start();
                        PushState();
                        return;

                    case "dismissError":
                        lastError = null;
                        PushState();
                        return;

                    default:
                        return;
                }
                ScheduleSave();
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                PushState();
            }
        }

        private void PushState()
        {
            UpdateTray(null);
            if (!UiReady) return;
            var e = selected;
            var n = e?.Nvml;
            var sw = Switchable();
            Post(new
            {
                type = "state",
                version = AppVersion,
                admin = isAdmin,
                accent = Accent,
                gpus = sw.Select(g => new
                {
                    key = g.Key,
                    name = g.Name,
                    vendor = g.Vendor,
                    integrated = g.Integrated,
                    vramMb = g.Nvml != null ? null : g.VramMb,
                    tunable = g.Tunable
                }),
                allGpus = allGpus.Select(g => new
                {
                    key = g.Key,
                    name = g.Name,
                    vendor = g.Vendor,
                    integrated = g.Integrated,
                    vramMb = g.Nvml != null ? null : g.VramMb,
                    tunable = g.Tunable,
                    ignored = g.Ignored,
                    inSwitcher = sw.Contains(g)
                }),
                gpu = new
                {
                    available = e != null,
                    tunable = n != null,
                    error = e == null
                        ? (allGpus.Count > 0 ? "No GPU is switched on. Turn one on in Settings → Graphics cards." : nvmlError ?? "No GPU was found.")
                        : null,
                    key = e?.Key,
                    vendor = e?.Vendor,
                    name = e?.Name,
                    integrated = e?.Integrated ?? false,
                    driver = n?.Driver,
                    vbios = n?.Vbios,
                    pcie = n?.Pcie
                },
                limits = n?.Limits,
                vf = CurveState(e),
                perfEnabled = settings.PerfRecording,
                perf = PerfState(),
                boostPeak = e?.Nvml != null ? PeakEffectiveClock(e) : (int?)null,
                boostLockMv = e != null && boostLockMv.TryGetValue(e.Key, out int blmv) ? blmv : (int?)null,
                memTests = settings.MemTests.Select(r => new { at = r.At.ToString("dd MMM HH:mm"), r.Gpu, r.MemOffset, r.MemClock, r.Seconds, r.TestedMb, r.Errors, r.BandwidthGBs, r.Passed, r.Note }),
                verify = VerifyState(e),
                verifyIntervalSec = settings.VerifyIntervalSec,
                autoReapply = settings.AutoReapply,
                details = n?.Details,
                clockLock = e != null && clockLocks.TryGetValue(e.Key, out int? clk) ? clk : null,
                fanCount = n?.Limits.FanCount ?? 0,
                syncSimilar = settings.SyncSimilar,
                similarCount = e == null ? 0 : gpus.Count(o => o != e && o.Nvml != null && o.DeviceId == e.DeviceId && o.Subsys == e.Subsys),
                reapplyOnResume = settings.ReapplyOnResume,
                crashGuard = settings.CrashGuard,
                startupDelaySec = settings.StartupDelaySec,
                graphs = settings.Graphs,
                hardwareSensors = settings.HardwareSensors,
                hwStatus,
                legacySensorsRemoved = settings.LegacySensorsRemoved,
                pawnIo = HardwareMonitor.PawnIoInstalled,
                trayItems = settings.TrayItems,
                caseFans = CaseFanState(),
                metricNames = Metrics.DynamicMetrics
                    .Where(m => settings.Osd.Items.Contains(m.Key) || settings.Graphs.Contains(m.Key))
                    .Select(m => new { key = m.Key, name = m.Name, shortName = m.Short, unit = m.Unit }),
                defaults = n?.Defaults(FactoryTemp(e)),
                applied = e != null && n != null ? settings.AppliedFor(e.Key) : new TuneState(),
                activeProfile = e != null && activeProfiles.TryGetValue(e.Key, out int ap) ? ap : 0,
                profiles = settings.Profiles,
                applyAtStartup = settings.ApplyAtStartup,
                startupProfile = settings.StartupProfile,
                osd = settings.Osd,
                frameCapture = new { running = frames.Running, error = frames.Error },
                hotkeys = settings.Hotkeys,
                hotkeyFailures,
                metrics = Metrics.All.Select(x => new { key = x.Key, name = x.Name, shortName = x.Short, unit = x.Unit }),
                pollMs = settings.PollMs,
                logEnabled = settings.LogEnabled,
                logFolder = settings.LogFolder,
                logFile = logger.IsOpen ? logger.FilePath : null,
                startWithWindows = startupTaskEnabled,
                startMinimized = settings.StartMinimized,
                closeToTray = settings.CloseToTray,
                error = lastError
            });
        }

        private object? CurveState(GpuEntry? e)
        {
            if (e == null || !curves.TryGetValue(e.Key, out var vf)) return null;
            return new
            {
                status = vf.Status,
                reason = vf.Reason,
                points = vf.Points.Select(p => new { mv = p.Mv, stock = p.StockMhz, delta = p.DeltaMhz }),
                canLock = vf.CanLock,
                lockedMv = vf.LockedMv,
                canVoltageBoost = vf.CanVoltageBoost,
                voltageBoost = vf.VoltageBoost
            };
        }

        private void PushHistory()
        {
            if (!UiReady) return;
            object[] items;
            lock (history) items = history.ToArray();
            Post(new { type = "history", items });
        }

        private void Notice(string text, string kind = "ok")
        {
            if (UiReady) Post(new { type = "notice", text, kind });
        }

        private void ShowError(string message)
        {
            lastError = message;
            Notice(message, "error");
            PushState();
        }

        /// <summary>Sends a message to both front ends: the native shell and, when it's running, the web view.</summary>
        private void Post(object message)
        {
            string json = JsonSerializer.Serialize(message, WebJson);
            if (webReady)
            {
                try { Web.CoreWebView2?.PostWebMessageAsJson(json); }
                catch { /* page reloading */ }
            }
            if (nativeReady) OnUiMessage(json);
        }

        /// <summary>A message only the web view needs (which page to show, resync its pending edits).</summary>
        private void PostWeb(object message)
        {
            if (!webReady) return;
            try { Web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message, WebJson)); }
            catch { /* page reloading */ }
        }

        private long lastTrayTick;
        private bool lastTrayRec;

        private void UpdateTray(Sample? s)
        {
            // Readings refresh the tray tooltip at most every 3 s: each change makes Explorer redo the icon's
            // tooltip and menu. State changes (s == null) and recording starting or stopping show at once.
            if (s != null)
            {
                long nowTick = Environment.TickCount64;
                bool rec = perf?.Recording == true;
                if (nowTick - lastTrayTick < 3000 && rec == lastTrayRec) return;
                lastTrayTick = nowTick;
                lastTrayRec = rec;
            }
            string tip = "GPU Clocksmith " + AppVersion;
            if (s?.Gpu != null)
            {
                var g = s.Gpu;
                var parts = new List<string>();
                if (g.Temp is double t) parts.Add($"{t:0} °C");
                if (g.Usage is double u) parts.Add($"{u:0}% load");
                if (g.CoreClock is double c) parts.Add($"{c:0} MHz");
                if (g.PowerW is double p) parts.Add($"{p:0} W");
                if (parts.Count > 0) tip = $"GPU Clocksmith {AppVersion} · " + string.Join(" · ", parts);
                if (s.Frames != null) tip += $"\n{s.Frames.ProcessName}: {s.Frames.Fps:0} FPS";
            }
            else if (s == null && lastTip != null)
            {
                tip = lastTip;
            }
            lastTip = tip;
            var e = selected;
            int active = e != null && activeProfiles.TryGetValue(e.Key, out int ap) ? ap : 0;
            if (perf?.Recording == true) tip = "● REC · " + tip;
            tray.Update(settings.Profiles, active, settings.Osd.Enabled, tip, perf == null ? (bool?)null : perf.Recording,
                        caseChannels.Count > 0 ? settings.CaseFans.Override : null, settings.CaseFans.QuietPercent);
        }

        private void ScheduleSave()
        {
            saveTimer.Stop();
            saveTimer.Start();
        }

        // ---------- Window / lifetime ----------

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!exiting && settings.CloseToTray)
            {
                e.Cancel = true;
                Hide();
                tray.ShowHintOnce();
                return;
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            if (!exiting) ExitApp();
        }

        private void ExitApp()
        {
            try { if (perf?.Recording == true) perf.Stop(); } catch { /* keep exiting */ }
            exiting = true;
            if (!cleanedUp)
            {
                cleanedUp = true;
                stopping = true;
                sampler?.Join(1500);
                saveTimer.Stop();
                // Clock offsets stay applied (as with other tuners), but fans must never be left
                // on a fixed duty with nothing running the curve.
                lock (fanLock)
                    foreach (var g in gpus) ReleaseFans(g);
                foreach (var g in gpus.Where(g => g.Nvml != null && clockLocks.TryGetValue(g.Key, out int? l) && l.HasValue))
                {
                    try { g.Nvml!.SetClockLock(null, settings.AppliedFor(g.Key).Tune); } catch { /* best effort */ }
                }
                try { crashWatcher?.Dispose(); } catch { }
                Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                foreach (var vf in curves.Values)
                {
                    try { if (vf.LockedMv.HasValue) vf.SetLock(null); } catch { /* best effort */ }
                }
                App.EmergencyRelease = null;
                frames.Stop();
                sysSensors.Dispose();
                DisposeHardware();
                counters.Dispose();
                logger.Close();
                hotkeys?.Dispose();
                overlay?.Close();
                settings.Save();
                tray.Dispose();
                nvapi?.Dispose();
                NvmlGpu.Shutdown();
            }
            System.Windows.Application.Current.Shutdown();
        }
    }
}
