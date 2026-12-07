using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace GpuClocksmith.Monitoring
{
    public sealed class FrameStats
    {
        public int ProcessId { get; set; }
        public string ProcessName { get; set; } = "";
        public double Fps { get; set; }
        public double FrameTimeMs { get; set; }
        public double Low1Fps { get; set; }
        public double Low01Fps { get; set; }
        public double[] RecentFrameTimes { get; set; } = Array.Empty<double>();
    }

    /// <summary>
    /// Measures game frame rates the way PresentMon does: by listening to the Present events that
    /// Direct3D 9/10/11/12 (DXGI) publish through Event Tracing for Windows. Nothing is injected into
    /// the game, so it is safe with anti-cheat. Needs administrator rights, like any ETW session.
    /// Vulkan and OpenGL games are counted when the NVIDIA driver presents them through DXGI
    /// (NVIDIA Control Panel, "Vulkan/OpenGL present method", the default on current drivers).
    /// </summary>
    public sealed class FrameMonitor : IDisposable
    {
        private const string SessionName = "GPUClocksmith-FrameTimes";
        private static readonly Guid DxgiProvider = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
        private static readonly Guid D3D9Provider = new Guid("783ACA0A-790E-4D7F-8451-AA850511C6B9");
        private const int DxgiPresentStart = 42;
        private const int DxgiPresentMpoStart = 55;
        private const int D3D9PresentStart = 1;

        private const int HistoryFrames = 2000; // for the 1% and 0.1% lows
        private const double FpsWindowMs = 1000;

        private sealed class Proc
        {
            public readonly Queue<double> Stamps = new Queue<double>();          // event time, ms
            public readonly Queue<double> FrameTimes = new Queue<double>();      // ms between presents
            public double LastStamp = double.NaN;
            public long LastArrival;                                            // Stopwatch ticks
            public string Name = "";
        }

        private readonly object gate = new object();
        private readonly Dictionary<int, Proc> procs = new Dictionary<int, Proc>();
        private readonly int ownPid = Environment.ProcessId;
        private TraceEventSession? session;
        private Thread? thread;

        private int stickyPid;

        public string? Error { get; private set; }
        public bool Running => session != null && Error == null;

        /// <summary>Apps never tracked (browsers, chat…). Set by the host.</summary>
        public Func<string, bool>? IsExcluded { get; set; }

        /// <summary>A process name to always follow while it draws frames (empty = automatic).</summary>
        public string Pinned { get; set; } = "";

        /// <summary>Names of the apps drawing frames right now (for the "follow this app" picker).</summary>
        public List<string> LiveApps()
        {
            long now = Stopwatch.GetTimestamp();
            lock (gate)
            {
                return procs.Where(kv => Seconds(now - kv.Value.LastArrival) < 2.5)
                            .Select(kv => { if (kv.Value.Name.Length == 0) kv.Value.Name = NameOf(kv.Key); return kv.Value.Name; })
                            .Where(n => IsExcluded == null || !IsExcluded(n))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                            .ToList();
            }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        public void Start()
        {
            if (session != null) return;
            Error = null;
            if (TraceEventSession.IsElevated() != true)
            {
                Error = "Frame rate capture needs administrator rights. Restart GPU Clocksmith as administrator.";
                return;
            }
            try
            {
                // Small buffers: only present events arrive (below), a few hundred a second at most.
                var s = new TraceEventSession(SessionName) { StopOnDispose = true, BufferSizeMB = 2 };
                // Windows filters by event ID before anything reaches GPU Clocksmith, so it only wakes for the frame
                // "Present" events it uses. Unfiltered, every DXGI/D3D9 event of every program on the PC
                // (hundreds of kinds) was delivered, decoded and thrown away. Event-ID filters need Windows 8.1+;
                // without them the providers are enabled unfiltered, as before.
                Enable(s, DxgiProvider, new List<int> { DxgiPresentStart, DxgiPresentMpoStart });
                Enable(s, D3D9Provider, new List<int> { D3D9PresentStart });
                s.Source.AllEvents += OnEvent;
                session = s;
                thread = new Thread(() =>
                {
                    try { s.Source.Process(); }
                    catch (Exception ex) { Error = "Frame rate capture stopped: " + ex.Message; }
                })
                // Below normal: never competes with the game for a core. ETW buffers the events meanwhile.
                { IsBackground = true, Name = "FrameMonitor", Priority = ThreadPriority.BelowNormal };
                thread.Start();
            }
            catch (Exception ex)
            {
                Error = "Couldn't start frame rate capture: " + ex.Message;
                try { session?.Dispose(); } catch { /* already gone */ }
                session = null;
            }
        }

        private static void Enable(TraceEventSession s, Guid provider, List<int> eventIds)
        {
            try
            {
                s.EnableProvider(provider, TraceEventLevel.Verbose, ulong.MaxValue,
                                 new TraceEventProviderOptions { EventIDsToEnable = eventIds });
            }
            catch
            {
                s.EnableProvider(provider, TraceEventLevel.Verbose, ulong.MaxValue);
            }
        }

        public void Stop()
        {
            var s = session;
            session = null;
            if (s == null) return;
            try { s.Dispose(); } catch { /* already stopped */ }
            thread?.Join(1000);
            thread = null;
            lock (gate) procs.Clear();
        }

        public void Dispose() => Stop();

        private void OnEvent(TraceEvent e)
        {
            int id = (int)e.ID;
            Guid provider = e.ProviderGuid;
            bool isPresent = (provider == DxgiProvider && (id == DxgiPresentStart || id == DxgiPresentMpoStart))
                             || (provider == D3D9Provider && id == D3D9PresentStart);
            if (!isPresent) return;

            int pid = e.ProcessID;
            if (pid <= 4 || pid == ownPid) return;
            double t = e.TimeStampRelativeMSec;
            long now = Stopwatch.GetTimestamp();

            lock (gate)
            {
                if (!procs.TryGetValue(pid, out var p))
                {
                    p = new Proc();
                    procs[pid] = p;
                }
                if (!double.IsNaN(p.LastStamp))
                {
                    double ft = t - p.LastStamp;
                    if (ft > 0 && ft < 5000)
                    {
                        p.FrameTimes.Enqueue(ft);
                        while (p.FrameTimes.Count > HistoryFrames) p.FrameTimes.Dequeue();
                    }
                }
                p.LastStamp = t;
                p.LastArrival = now;
                p.Stamps.Enqueue(t);
                while (p.Stamps.Count > 0 && t - p.Stamps.Peek() > FpsWindowMs) p.Stamps.Dequeue();
            }
        }

        /// <summary>Stats for the app in front (the foreground window's process), if it is drawing frames.</summary>
        public FrameStats? Current()
        {
            if (session == null) return null;
            long now = Stopwatch.GetTimestamp();
            int foreground = 0;
            try
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint fg);
                foreground = (int)fg;
            }
            catch { /* no foreground window */ }

            int pid;
            Proc chosen;
            double[] frameTimes;
            double fps;
            lock (gate)
            {
                // Forget processes that stopped presenting a while ago.
                foreach (var dead in procs.Where(kv => Seconds(now - kv.Value.LastArrival) > 10).Select(kv => kv.Key).ToList())
                    procs.Remove(dead);

                var live = procs.Where(kv => Seconds(now - kv.Value.LastArrival) < 2.5).ToList();
                if (live.Count == 0) return null;

                foreach (var kv in live)
                    if (kv.Value.Name.Length == 0) kv.Value.Name = NameOf(kv.Key);
                var eligible = live.Where(kv => IsExcluded == null || !IsExcluded(kv.Value.Name)).ToList();

                // 1. An app the user pinned. 2. The app in front. 3. The game that was last in front
                // (so clicking the overlay on a second monitor, or the desktop, keeps the reading).
                var pick = Pinned.Length > 0
                    ? eligible.FirstOrDefault(kv => string.Equals(kv.Value.Name, Pinned, StringComparison.OrdinalIgnoreCase))
                    : default;
                if (pick.Value is null) pick = eligible.FirstOrDefault(kv => kv.Key == foreground);
                if (pick.Value is null && stickyPid != 0) pick = eligible.FirstOrDefault(kv => kv.Key == stickyPid);
                if (pick.Value is null) return null;
                stickyPid = pick.Key;
                pid = pick.Key;
                chosen = pick.Value;
                frameTimes = chosen.FrameTimes.ToArray();
                fps = chosen.Stamps.Count;
                if (chosen.Stamps.Count >= 2)
                {
                    double span = chosen.Stamps.Last() - chosen.Stamps.Peek();
                    if (span > 0) fps = (chosen.Stamps.Count - 1) * 1000.0 / span;
                }
                if (chosen.Name.Length == 0) chosen.Name = NameOf(pid);
            }

            var stats = new FrameStats
            {
                ProcessId = pid,
                ProcessName = chosen.Name,
                Fps = Math.Round(fps, 1)
            };
            if (frameTimes.Length > 0)
            {
                int recentCount = Math.Min(frameTimes.Length, Math.Max(1, (int)Math.Round(fps)));
                stats.FrameTimeMs = Math.Round(frameTimes.Skip(frameTimes.Length - recentCount).Average(), 2);
                var sorted = (double[])frameTimes.Clone();
                Array.Sort(sorted);
                double p99 = sorted[Math.Min(sorted.Length - 1, (int)Math.Floor(sorted.Length * 0.99))];
                double p999 = sorted[Math.Min(sorted.Length - 1, (int)Math.Floor(sorted.Length * 0.999))];
                stats.Low1Fps = p99 > 0 ? Math.Round(1000.0 / p99, 1) : 0;
                stats.Low01Fps = p999 > 0 ? Math.Round(1000.0 / p999, 1) : 0;
                stats.RecentFrameTimes = frameTimes.Skip(Math.Max(0, frameTimes.Length - 120)).ToArray();
            }
            return stats;
        }

        private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;

        private static string NameOf(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return p.ProcessName;
            }
            catch { return "PID " + pid; }
        }
    }
}
