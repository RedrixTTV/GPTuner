using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using GpuClocksmith.Gpu;
using GpuClocksmith.Monitoring;

namespace GpuClocksmith
{
    /// <summary>
    /// Performance recording and Benchmark compare. Everything here is behind settings.PerfRecording:
    /// when it is off, <see cref="perf"/> is null, the hotkey isn't registered and no sample is recorded.
    /// </summary>
    public partial class MainWindow
    {
        private PerfRecorder? perf;

        private void InitPerf()
        {
            perf = settings.PerfRecording ? new PerfRecorder() : null;
        }

        /// <summary>Hotkeys to register: the recording hotkey only while the feature is on.</summary>
        private Dictionary<string, HotkeySetting> ActiveHotkeys() =>
            settings.PerfRecording ? settings.Hotkeys : settings.Hotkeys.Where(kv => kv.Key != "perfRecord").ToDictionary(kv => kv.Key, kv => kv.Value);

        private Dictionary<string, string> PerfSettingsSnapshot(GpuEntry e)
        {
            var st = settings.AppliedFor(e.Key);
            var t = st.Tune;
            var d = new Dictionary<string, string>();
            if (e.Nvml == null) { d["GPU"] = "monitoring only"; return d; }
            d["Core clock"] = t.UsesCurve ? $"V/F curve ({t.CurveDeltas!.Count} points, up to {(t.CurveDeltas.Count > 0 ? t.CurveDeltas.Max(x => x.Mhz) : 0):+0;-0;0} MHz)" : $"{t.CoreOffset:+0;-0;0} MHz";
            d["Memory clock"] = $"{t.MemOffset:+0;-0;0} MHz";
            d["Power limit"] = $"{Math.Round(e.Nvml.TargetWatts(t))} W";
            d["Temperature limit"] = $"{t.TempLimit} °C";
            if (t.VoltageBoost is int vb) d["Core voltage"] = vb + " %";
            if (t.MaxClock > 0) d["Clock cap"] = t.MaxClock + " MHz";
            if (t.MinClock > 0) d["Clock floor"] = t.MinClock + " MHz";
            if (clockLocks.TryGetValue(e.Key, out int? lk) && lk.HasValue) d["Boost lock"] = lk + " MHz";
            d["Fans"] = st.FanMode == FanModes.Auto ? "card's own curve" : st.FanMode == FanModes.Fixed ? st.FanFixed + " %" : "GPU Clocksmith curve";
            if (activeProfiles.TryGetValue(e.Key, out int ap) && ap > 0) d["Profile"] = "Profile " + ap;
            return d;
        }

        private void TogglePerfRecording()
        {
            if (perf == null || selected == null) return;
            if (perf.Recording) StopPerf();
            else
            {
                perf.Start(selected.Key, selected.Name, PerfSettingsSnapshot(selected));
                Notice(PerfRecorder.Has("A") ? "Recording run B (the comparison run)" : "Recording run A (the baseline)");
                UpdateTray(null);
                PushState();
            }
        }

        private void StopPerf()
        {
            if (perf == null || !perf.Recording) return;
            string? slot;
            try { slot = perf.Stop(); }
            catch (Exception ex) { ShowError("Couldn't save the recording: " + ex.Message); slot = null; }
            perfInfoStale = true;
            if (slot == null) Notice("Recording too short to keep", "error");
            else Notice(slot == "A" ? "Run A saved. Change your settings and record run B." : "Run B saved. Open Benchmark compare to see the difference.");
            UpdateTray(null);
            PushState();
        }

        /// <summary>Called for every full sample of the selected GPU.</summary>
        private void RecordPerf(Dictionary<string, double?> values, Sample s, GpuEntry? forGpu)
        {
            if (perf == null || !perf.Recording || forGpu?.Key != perf.GpuKey) return;
            perf.Add(values, s.Frames?.ProcessName);
        }

        // Summaries of the saved runs, read from disk only when they change (not on every state push).
        private object? perfInfoA, perfInfoB;
        private bool perfInfoStale = true;

        private object? PerfState()
        {
            if (perf == null) return null;
            if (perfInfoStale)
            {
                object? Info(PerfRun? r) => r == null ? null : new { start = r.Start.ToString("dd MMM HH:mm"), seconds = Math.Round((r.End - r.Start).TotalSeconds), game = r.Game, samples = r.T.Count };
                perfInfoA = Info(PerfRecorder.Has("A") ? PerfRecorder.Load("A") : null);
                perfInfoB = Info(PerfRecorder.Has("B") ? PerfRecorder.Load("B") : null);
                perfInfoStale = false;
            }
            object? a = perfInfoA, b = perfInfoB;
            return new
            {
                recording = perf.Recording,
                startedAt = perf.Recording ? DateTimeOffset.Now.ToUnixTimeMilliseconds() - (long)(perf.Elapsed * 1000) : 0,
                samples = perf.Samples,
                a,
                b
            };
        }

        private void OnPerfMessage(string type, JsonElement m)
        {
            switch (type)
            {
                case "perfEnabled":
                    settings.PerfRecording = m.GetProperty("value").GetBoolean();
                    if (!settings.PerfRecording) { perf?.Discard(); perf = null; }
                    else if (perf == null) perf = new PerfRecorder();
                    hotkeyFailures = hotkeys?.Register(ActiveHotkeys()) ?? new List<string>();
                    ScheduleSave();
                    PushState();
                    return;

                case "perfToggle":
                    TogglePerfRecording();
                    return;

                case "perfCompare":
                {
                    if (perf == null) return;
                    var a = PerfRecorder.Load("A");
                    var b = PerfRecorder.Load("B");
                    Post(new { type = "perfCompare", a = a == null ? null : PerfRecorder.Describe(a), b = b == null ? null : PerfRecorder.Describe(b) });
                    return;
                }

                case "perfDiscard":
                    // After the comparison has been viewed (or on request): both runs are deleted.
                    PerfRecorder.DeleteAll();
                    perfInfoStale = true;
                    PushState();
                    return;
            }
        }
    }
}
