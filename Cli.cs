using System;
using System.Linq;
using System.Text;
using GpuClocksmith.Gpu;

namespace GpuClocksmith
{
    /// <summary>Read-only command-line reports: --list-gpus, --status, --vf-curve.</summary>
    internal static class Cli
    {
        public static string Report(string[] args)
        {
            var r = new StringBuilder();
            bool list = args.Any(a => a.Equals("--list-gpus", StringComparison.OrdinalIgnoreCase));
            bool status = args.Any(a => a.Equals("--status", StringComparison.OrdinalIgnoreCase));
            bool curve = args.Any(a => a.Equals("--vf-curve", StringComparison.OrdinalIgnoreCase));

            string? err = NvmlGpu.Init();
            try
            {
                var gpus = GpuCatalog.Build(err);
                if (gpus.Count == 0) return "No GPU found." + (err != null ? " " + err : "");

                var settings = AppSettings.Load();
                using var api = gpus.Any(g => g.Nvml != null) ? NvApi.Open() : null;
                string driver = api != null && api.Ready ? api.DriverVersion() : "";

                for (int i = 0; i < gpus.Count; i++)
                {
                    var g = gpus[i];
                    bool ignored = !settings.IsGpuOn(g, gpus);
                    r.AppendLine($"GPU {i + 1}: {g.Name}  [{(g.Integrated ? "integrated" : "discrete")}, {(g.Tunable ? "tuning + monitoring" : "monitoring")}]" + (ignored ? "  (off in GPU Clocksmith)" : ""));
                    if (list || ignored) continue;

                    var n = g.Nvml;
                    if (n == null) { r.AppendLine("  (AMD/Intel: open GPU Clocksmith for load, memory and the sensors the driver reports)"); continue; }

                    if (status)
                    {
                        var s = n.Read();
                        r.AppendLine($"  Temperature {Fmt(s.Temp)} °C (target {Fmt(s.TempLimit)} °C)   Load {Fmt(s.Usage)} %   P-state P{s.PState?.ToString() ?? "?"}");
                        r.AppendLine($"  Core {Fmt(s.CoreClock)} MHz (offset {Signed(s.CoreOffset)})   Memory {Fmt(s.MemClock)} MHz (offset {Signed(s.MemOffset)})");
                        r.AppendLine($"  Power {Fmt(s.PowerW)} W of {Fmt(s.PowerLimitW)} W   Fan {Fmt(s.Fan)} %   VRAM {Fmt(s.VramUsedMb)} / {Fmt(s.VramTotalMb)} MB");
                        r.AppendLine($"  Limited by: {(s.Limits.Count > 0 ? string.Join(", ", s.Limits) : "nothing")}");
                    }
                    if (curve)
                    {
                        if (api == null || !api.Ready) { r.AppendLine("  Curve: NVAPI unavailable."); continue; }
                        settings.VfCalibrations.TryGetValue(n.Uuid, out var cal);
                        var vf = VfCurve.Open(api, n, driver, cal);
                        if (vf == null || vf.Status == VfStatus.Unavailable) { r.AppendLine("  Curve: " + (vf?.Reason ?? "not available")); continue; }
                        if (vf.Status != VfStatus.Ready) r.AppendLine("  (units not yet confirmed by the self-test; clocks may read ×2)");
                        r.AppendLine("     mV   stock MHz   offset   clock MHz");
                        foreach (var p in vf.Points)
                            r.AppendLine($"  {p.Mv,5} {p.StockMhz,11} {Signed(p.DeltaMhz),8} {p.StockMhz + p.DeltaMhz,11}");
                    }
                }
                return r.ToString();
            }
            finally { NvmlGpu.Shutdown(); }
        }

        private static string Fmt(double? v) => v.HasValue ? v.Value.ToString("0") : "–";
        private static string Fmt(int? v) => v.HasValue ? v.Value.ToString() : "–";
        private static string Signed(int? v) => v.HasValue ? (v.Value > 0 ? "+" : "") + v.Value : "–";
    }
}
