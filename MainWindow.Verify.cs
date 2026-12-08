using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using GpuClocksmith.Gpu;

namespace GpuClocksmith
{
    /// <summary>
    /// Read-back verification: after every apply (and then every few seconds) each value GPU Clocksmith set is
    /// read back from the driver and compared with what was asked for. Nothing here writes to the GPU
    /// unless the user turned on "Re-apply when settings drift".
    /// </summary>
    public partial class MainWindow
    {
        public static class CheckState
        {
            public const string Ok = "ok";             // read back and matches
            public const string Mismatch = "mismatch"; // read back and differs
            public const string Failed = "failed";     // the driver refused it when applied
            public const string NoReadback = "sent";   // applied without error, but the driver can't report it
        }

        public sealed class CheckItem
        {
            public string Key { get; set; } = "";
            public string Name { get; set; } = "";
            public string Expected { get; set; } = "";
            public string Actual { get; set; } = "";
            public string State { get; set; } = CheckState.Ok;
            public string? Note { get; set; }
        }

        public sealed class GpuCheck
        {
            public DateTime At { get; set; }
            public List<CheckItem> Items { get; set; } = new List<CheckItem>();
            public int Problems => Items.Count(i => i.State == CheckState.Mismatch || i.State == CheckState.Failed);
        }

        private readonly Dictionary<string, GpuCheck> checks = new Dictionary<string, GpuCheck>();
        private readonly Dictionary<string, List<string>> applyErrors = new Dictionary<string, List<string>>();
        private readonly HashSet<string> appliedThisSession = new HashSet<string>();
        private readonly Dictionary<string, DateTime> lastAutoReapply = new Dictionary<string, DateTime>();
        private DispatcherTimer? verifyTimer;
        private DateTime nextVerify = DateTime.MaxValue;

        private void StartVerifier()
        {
            verifyTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            verifyTimer.Tick += (_, _) =>
            {
                if (DateTime.Now < nextVerify || memTestActive) return; // the memory test changes the offset on purpose
                VerifyAll(allowReapply: true);
            };
            verifyTimer.Start();
        }

        /// <summary>Called by ApplyTo: remember what failed and check again once the driver has settled.</summary>
        private void NoteApplied(GpuEntry e, List<string> errors)
        {
            appliedThisSession.Add(e.Key);
            applyErrors[e.Key] = new List<string>(errors);
            nextVerify = DateTime.Now.AddSeconds(1.5);
        }

        private void ScheduleNextVerify()
        {
            nextVerify = settings.VerifyIntervalSec > 0 ? DateTime.Now.AddSeconds(settings.VerifyIntervalSec) : DateTime.MaxValue;
        }

        private void VerifyAll(bool allowReapply)
        {
            ScheduleNextVerify();
            var drifted = new List<GpuEntry>();
            foreach (var e in gpus.Where(g => g.Nvml != null && appliedThisSession.Contains(g.Key)))
            {
                GpuCheck c;
                try { c = Verify(e); }
                catch (Exception ex)
                {
                    c = new GpuCheck { At = DateTime.Now };
                    c.Items.Add(new CheckItem { Key = "error", Name = "Read-back", State = CheckState.Mismatch, Expected = "", Actual = "", Note = ex.Message });
                }
                checks[e.Key] = c;
                if (c.Items.Any(i => i.State == CheckState.Mismatch)) drifted.Add(e);
            }

            if (allowReapply && settings.AutoReapply)
            {
                foreach (var e in drifted)
                {
                    // At most once every 5 minutes per card, so a driver that keeps refusing can't loop.
                    if (lastAutoReapply.TryGetValue(e.Key, out var t) && DateTime.Now - t < TimeSpan.FromMinutes(5)) continue;
                    lastAutoReapply[e.Key] = DateTime.Now;
                    ApplyTo(e, settings.AppliedFor(e.Key).Clone(), activeProfiles.TryGetValue(e.Key, out int ap) ? ap : 0, quiet: true, sync: false);
                    Notice($"{e.Name}: settings had drifted and were re-applied");
                }
            }
            PushVerify();
        }

        private static bool HasError(List<string> errs, string prefix) => errs.Any(x => x.StartsWith(prefix + ":", StringComparison.Ordinal));
        private static string ErrorFor(List<string> errs, string prefix) =>
            errs.FirstOrDefault(x => x.StartsWith(prefix + ":", StringComparison.Ordinal))?.Substring(prefix.Length + 1).Trim() ?? "";

        private static string Signed(int v, string unit) => (v > 0 ? "+" : "") + v + " " + unit;

        private GpuCheck Verify(GpuEntry e)
        {
            var n = e.Nvml!;
            var l = n.Limits;
            var st = settings.AppliedFor(e.Key);
            var t = st.Tune;
            var errs = applyErrors.TryGetValue(e.Key, out var x) ? x : new List<string>();
            var now = n.ReadCurrent(FactoryTemp(e));
            var c = new GpuCheck { At = DateTime.Now };
            curves.TryGetValue(e.Key, out var vf);
            bool wantCurve = t.UsesCurve;

            void Compare(string key, string name, string prefix, bool can, int want, int got, int tol, string unit, bool signed)
            {
                if (!can) return;
                var item = new CheckItem
                {
                    Key = key,
                    Name = name,
                    Expected = signed ? Signed(want, unit) : want + " " + unit,
                    Actual = signed ? Signed(got, unit) : got + " " + unit
                };
                if (HasError(errs, prefix)) { item.State = CheckState.Failed; item.Note = ErrorFor(errs, prefix); }
                else item.State = Math.Abs(want - got) <= tol ? CheckState.Ok : CheckState.Mismatch;
                c.Items.Add(item);
            }

            int coreWant = wantCurve ? 0 : Math.Clamp(t.CoreOffset, l.CoreMin, l.CoreMax);
            Compare("core", "Core clock offset", "Core clock", l.CanCore, coreWant, now.CoreOffset, 0, "MHz", true);
            Compare("mem", "Memory clock offset", "Memory clock", l.CanMem, Math.Clamp(t.MemOffset, l.MemMin, l.MemMax), now.MemOffset, 1, "MHz", true);
            if (l.CanPower && n.ReadPowerLimitW() is double gotW)
                Compare("power", "Power limit", "Power limit", true, (int)Math.Round(n.TargetWatts(t)), (int)Math.Round(gotW), 1, "W", false);
            Compare("temp", "Temperature limit", "Temperature limit", l.CanTemp, Math.Clamp(t.TempLimit, l.TempMin, l.TempMax), now.TempLimit, 0, "°C", false);

            // The curve is only checked while it's switched on: with "V/F curve" off it's ignored on purpose.
            if (wantCurve)
            {
                var item = new CheckItem { Key = "curve", Name = "V/F curve", Expected = wantCurve ? $"{t.CurveDeltas!.Count} custom points" : "stock (no per-point offsets)" };
                if (HasError(errs, "Custom curve") || HasError(errs, "Curve reset"))
                {
                    item.State = CheckState.Failed;
                    item.Actual = "not applied";
                    item.Note = ErrorFor(errs, HasError(errs, "Custom curve") ? "Custom curve" : "Curve reset");
                }
                else if (vf == null || vf.Status != VfStatus.Ready)
                {
                    item.State = CheckState.Failed;
                    item.Actual = "curve editing off";
                    item.Note = vf?.Reason;
                }
                else
                {
                    var r = vf.VerifyCurve(wantCurve ? t.CurveDeltas : null, l.CoreMin, l.CoreMax);
                    if (r == null) { item.State = CheckState.NoReadback; item.Actual = "couldn't read the curve"; }
                    else
                    {
                        item.State = r.Value.wrong == 0 ? CheckState.Ok : CheckState.Mismatch;
                        item.Actual = r.Value.wrong == 0 ? $"all {r.Value.total} points match" : $"{r.Value.wrong} of {r.Value.total} points differ";
                    }
                }
                c.Items.Add(item);
            }

            if (t.VoltageBoost is int vb && vf != null && vf.CanVoltageBoost)
            {
                vf.RefreshExtras();
                Compare("voltage", "Core voltage boost", "Voltage boost", true, vb, vf.VoltageBoost ?? -1, 0, "%", false);
            }

            if (t.MaxClock > 0 || t.MinClock > 0)
                c.Items.Add(new CheckItem
                {
                    Key = "clockRange", Name = "Core clock range",
                    Expected = $"{(t.MinClock > 0 ? t.MinClock : l.ClockMin)}–{(t.MaxClock > 0 ? t.MaxClock : l.ClockMax)} MHz",
                    Actual = HasError(errs, "Clock curve") ? "refused" : "set",
                    State = HasError(errs, "Clock curve") ? CheckState.Failed : CheckState.NoReadback,
                    Note = HasError(errs, "Clock curve") ? ErrorFor(errs, "Clock curve") : "The driver has no way to read a clock range back."
                });
            if (t.MemMaxClock > 0 || t.MemMinClock > 0)
                c.Items.Add(new CheckItem
                {
                    Key = "memRange", Name = "Memory clock range",
                    Expected = $"{(t.MemMinClock > 0 ? t.MemMinClock : l.MemClockMin)}–{(t.MemMaxClock > 0 ? t.MemMaxClock : l.MemClockMax)} MHz",
                    Actual = HasError(errs, "Memory clock range") ? "refused" : "set",
                    State = HasError(errs, "Memory clock range") ? CheckState.Failed : CheckState.NoReadback,
                    Note = HasError(errs, "Memory clock range") ? ErrorFor(errs, "Memory clock range") : "The driver has no way to read a clock range back."
                });
            if (boostLockMv.ContainsKey(e.Key)) vf?.RefreshExtras();
            if (clockLocks.TryGetValue(e.Key, out int? lk) && lk.HasValue)
                c.Items.Add(new CheckItem
                {
                    Key = "clockLock", Name = "Boost lock",
                    Expected = boostLockMv.TryGetValue(e.Key, out int bmv) ? $"{bmv} mV point ({lk} MHz)" : lk + " MHz",
                    Actual = HasError(errs, "Clock lock") ? "refused"
                           : boostLockMv.ContainsKey(e.Key) ? (vf?.LockedMv is int lmv ? $"{lmv} mV point" : "not held") : "set",
                    State = HasError(errs, "Clock lock") ? CheckState.Failed
                          : boostLockMv.ContainsKey(e.Key) ? (vf != null && vf.LockedMv == BoostMv(e.Key) ? CheckState.Ok : CheckState.Mismatch)
                          : CheckState.NoReadback,
                    Note = HasError(errs, "Clock lock") ? ErrorFor(errs, "Clock lock")
                         : boostLockMv.ContainsKey(e.Key) ? null : "The driver has no way to read an NVML clock lock back."
                });

            // Fans: manual/curve fans should be heading where GPU Clocksmith last sent them.
            if (l.CanFan && l.FanCount > 0)
            {
                lock (fanLock)
                {
                    for (int i = 0; i < l.FanCount; i++)
                    {
                        bool linked = st.FanSync || e.PerFan.Count < 2 || i >= e.PerFan.Count;
                        var ctl = linked ? e.Fan : e.PerFan[i];
                        string mode = linked ? st.FanMode : st.FanFor(i).Mode;
                        string name = l.FanCount > 1 ? $"Fan {i + 1}" : "Fan";
                        if (mode == FanModes.Auto)
                        {
                            c.Items.Add(new CheckItem { Key = "fan" + i, Name = name, Expected = "card's own curve", Actual = "card's own curve", State = CheckState.Ok });
                            continue;
                        }
                        int? target = n.ReadFanTarget(i);
                        if (ctl.Stopped)
                        {
                            // Fan stop hands the fans to the card's own control, which reports its minimum
                            // (often 30 %) as the target while its zero-RPM mode keeps the fans still.
                            c.Items.Add(new CheckItem
                            {
                                Key = "fan" + i, Name = name,
                                Expected = "card's own control (fan stop)",
                                Actual = target.HasValue ? $"card's own control ({target} % target)" : "card's own control",
                                State = CheckState.Ok,
                                Note = "Fan stop is active. The card reports its lowest speed as the target, but its zero-RPM mode keeps the fans still; check the RPM reading."
                            });
                            continue;
                        }
                        int? sent = ctl.Commanded;
                        var item = new CheckItem
                        {
                            Key = "fan" + i, Name = name,
                            Expected = sent.HasValue ? sent + " %" : "waiting for first update",
                            Actual = target.HasValue ? target + " %" : "unknown"
                        };
                        if (!sent.HasValue) item.State = CheckState.NoReadback;
                        else if (!target.HasValue) { item.State = CheckState.NoReadback; item.Note = "The driver didn't report the fan target."; }
                        else item.State = Math.Abs(sent.Value - target.Value) <= 2 ? CheckState.Ok : CheckState.Mismatch;
                        c.Items.Add(item);
                    }
                }
            }

            // Anything else the driver refused (not covered above) still shows up.
            string[] known = { "Core clock", "Memory clock", "Power limit", "Temperature limit", "Custom curve", "Curve reset", "Voltage boost", "Clock curve", "Memory clock range", "Clock lock" };
            foreach (var err in errs.Where(er => !known.Any(k => er.StartsWith(k, StringComparison.Ordinal))))
                c.Items.Add(new CheckItem { Key = "other", Name = err.Split(':')[0], Expected = "applied", Actual = "refused", State = CheckState.Failed, Note = err });
            return c;
        }

        private int? BoostMv(string key) => boostLockMv.TryGetValue(key, out int v) ? v : (int?)null;

        private object? VerifyState(GpuEntry? e)
        {
            if (e == null || e.Nvml == null) return null;
            if (!checks.TryGetValue(e.Key, out var c))
                return new { status = appliedThisSession.Contains(e.Key) ? "checking" : "idle", items = Array.Empty<object>() };
            int problems = c.Problems;
            int sent = c.Items.Count(i => i.State == CheckState.NoReadback);
            return new
            {
                status = problems > 0 ? "problem" : "ok",
                at = c.At.ToString("HH:mm:ss"),
                problems,
                verified = c.Items.Count(i => i.State == CheckState.Ok),
                unreadable = sent,
                items = c.Items.Select(i => new { key = i.Key, name = i.Name, expected = i.Expected, actual = i.Actual, state = i.State, note = i.Note })
            };
        }

        private void PushVerify()
        {
            if (!UiReady) return;
            Post(new
            {
                type = "verify",
                gpu = selected?.Key,
                verify = VerifyState(selected),
                intervalSec = settings.VerifyIntervalSec,
                autoReapply = settings.AutoReapply
            });
        }
    }
}
