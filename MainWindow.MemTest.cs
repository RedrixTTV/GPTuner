using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using GpuClocksmith.Gpu;

namespace GpuClocksmith
{
    /// <summary>
    /// Host side of the Memory tab. The test itself runs on the GPU through WebGPU compute shaders in the
    /// UI; the host only (a) sets a temporary memory offset for the step search, (b) puts the saved
    /// settings back afterwards, and (c) keeps the results. Nothing here is saved as the applied settings.
    /// </summary>
    public partial class MainWindow
    {
        private bool memTestActive;
        private string? memTestGpu;

        private void OnMemTestMessage(string type, JsonElement m)
        {
            var e = selected;
            switch (type)
            {
                case "memTestStart":
                    memTestActive = true;
                    memTestGpu = e?.Key;
                    break;

                case "memTestOffset":
                {
                    // Step search: change only the memory offset, on top of what is applied now.
                    if (e?.Nvml == null) { Post(new { type = "memTestOffsetDone", ok = false, error = NotTunableMessage() }); return; }
                    var t = settings.AppliedFor(e.Key).Tune.Clone();
                    var l = e.Nvml.Limits;
                    t.MemOffset = Math.Clamp(Int(m.GetProperty("mhz")), l.MemMin, l.MemMax);
                    var errs = e.Nvml.Apply(t);
                    var now = e.Nvml.ReadCurrent(FactoryTemp(e));
                    bool ok = errs.Count == 0 && Math.Abs(now.MemOffset - t.MemOffset) <= 1;
                    Post(new
                    {
                        type = "memTestOffsetDone",
                        ok,
                        mhz = t.MemOffset,
                        readBack = now.MemOffset,
                        error = errs.Count > 0 ? string.Join("; ", errs) : ok ? null : $"the driver reports {now.MemOffset} MHz instead of {t.MemOffset} MHz"
                    });
                    return;
                }

                case "memTestEnd":
                {
                    memTestActive = false;
                    // The test held the web view awake; let it pause again if it's out of sight.
                    Dispatcher.BeginInvoke(new Action(UpdateBackgroundState));
                    // keep = an offset the step search found and the user chose to keep.
                    var target = memTestGpu != null ? gpus.FirstOrDefault(g => g.Key == memTestGpu) : e;
                    memTestGpu = null;
                    if (target?.Nvml == null) return;
                    var st = settings.AppliedFor(target.Key).Clone();
                    if (m.TryGetProperty("keep", out var k) && k.ValueKind == JsonValueKind.Number)
                    {
                        st.Tune.MemOffset = Int(k);
                        ApplyTo(target, st, 0);
                    }
                    else if (m.TryGetProperty("changed", out var ch) && ch.ValueKind == JsonValueKind.True)
                    {
                        ApplyTo(target, st, activeProfiles.TryGetValue(target.Key, out int ap) ? ap : 0, quiet: true, sync: false);
                        Notice("Memory test finished: your saved settings are back");
                    }
                    else PushState();
                    return;
                }

                case "memTestSave":
                {
                    var r = new MemTestResult
                    {
                        At = DateTime.Now,
                        Gpu = e?.Name ?? "",
                        MemOffset = Int(m.GetProperty("memOffset")),
                        MemClock = m.TryGetProperty("memClock", out var mc) && mc.ValueKind == JsonValueKind.Number ? Int(mc) : 0,
                        Seconds = Int(m.GetProperty("seconds")),
                        TestedMb = Int(m.GetProperty("testedMb")),
                        Errors = (long)m.GetProperty("errors").GetDouble(),
                        BandwidthGBs = Math.Round(m.GetProperty("bandwidth").GetDouble(), 1),
                        Passed = m.GetProperty("passed").GetBoolean(),
                        Note = m.TryGetProperty("note", out var nt) ? nt.GetString() : null
                    };
                    settings.MemTests.Insert(0, r);
                    if (settings.MemTests.Count > 50) settings.MemTests.RemoveRange(50, settings.MemTests.Count - 50);
                    ScheduleSave();
                    PushState();
                    return;
                }

                case "memTestClear":
                    settings.MemTests.Clear();
                    ScheduleSave();
                    PushState();
                    return;
            }
        }
    }
}
