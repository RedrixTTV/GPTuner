using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace GpuClocksmith.Gpu
{
    public sealed class ProbeSummary
    {
        public string ReportPath { get; set; } = "";
        public List<ProbeGpuResult> Gpus { get; set; } = new List<ProbeGpuResult>();
        public string? Error { get; set; }
    }

    public sealed class ProbeGpuResult
    {
        public string Name { get; set; } = "";
        public bool MaskOk { get; set; }
        public bool CurveOk { get; set; }
        public bool TableOk { get; set; }
        public bool VoltageOk { get; set; }
        public int Points { get; set; }
        public double? MinMv { get; set; }
        public double? MaxMv { get; set; }
        public double? MinMhz { get; set; }
        public double? MaxMhz { get; set; }
        public double? VoltageMv { get; set; }
        public string Verdict { get; set; } = "";
    }

    /// <summary>
    /// Read-only check of the voltage/frequency curve interface on this PC. It calls only Get…
    /// functions, writes everything it saw (raw bytes and decoded values) to a text report, and
    /// judges whether the published layouts match this driver and GPU. Nothing on the card changes.
    /// </summary>
    public static class NvApiProbe
    {
        // Structure sizes and versions as published by nvapi-rs (each checked: size = sum of fields).
        private const int MASK_SIZE = 0x182C, MASK_VER = 1;          // version, mask[4], unknown[8], 103 × 24-byte entries, 916 × u32
        private const int VFP_SIZE = 0x1C28, VFP_VER = 1;            // version, mask[4], unknown[12], 80 + 23 × 28-byte entries, 1064 × u32
        private const int TABLE_SIZE = 0x2420, TABLE_VER = 1;        // version, mask[4], unknown[12], 80 × 36-byte deltas, mem[23], mem[23], 1529 × u32
        private const int RANGES_SIZE = 0x928, RANGES_VER = 1;
        private const int LOCK_SIZE = 0x30C, LOCK_VER = 2;           // version, flags, count, 32 × 24-byte entries
        private const int VOLT_SIZE = 140, VOLT_VER = 1;             // version, flags, count, unknown, value_uV, buf[30]
        private const int BOOST_SIZE = 40, BOOST_VER = 1;            // version, percent, unknown[8]

        private const int HEADER = 68;      // version + mask[4] + unknown[12]
        private const int GPU_POINTS = 80;
        private const int MEM_POINTS = 23;
        private const int VFP_ENTRY = 28;   // a, freq, voltage_uV, d, e, f, g
        private const int DELTA_ENTRY = 36; // a, b, c, d, e, freqDelta, g, h, i

        public static ProbeSummary Run(string appVersion, Func<uint, uint, (int? coreOffset, double? coreClock)?>? nvmlLookup)
        {
            var summary = new ProbeSummary();
            var r = new StringBuilder();
            void L(string s = "") => r.AppendLine(s);

            L("GPU Clocksmith voltage/frequency curve diagnostic (READ-ONLY: nothing on the GPU was changed)");
            L($"GPU Clocksmith {appVersion} · {DateTime.Now:yyyy-MM-dd HH:mm:ss} · {Environment.OSVersion.VersionString} · {(Environment.Is64BitProcess ? "64-bit" : "32-bit")}");
            L("Layouts and function IDs: nvapi-rs (github.com/arcnmx/nvapi-rs).");
            L(new string('=', 78));

            using var api = NvApi.Open();
            if (!api.Ready)
            {
                summary.Error = api.Error;
                L("NVAPI unavailable: " + api.Error);
                return Save(summary, r);
            }
            L("Driver: " + api.DriverVersion());
            foreach (var (name, id) in new[]
            {
                ("GetClockBoostMask", NvApi.ID_GPU_GetClockBoostMask), ("GetVFPCurve", NvApi.ID_GPU_GetVFPCurve),
                ("GetClockBoostTable", NvApi.ID_GPU_GetClockBoostTable), ("GetClockBoostRanges", NvApi.ID_GPU_GetClockBoostRanges),
                ("GetClockBoostLock", NvApi.ID_GPU_GetClockBoostLock), ("GetCurrentVoltage", NvApi.ID_GPU_GetCurrentVoltage),
                ("GetCoreVoltageBoostPercent", NvApi.ID_GPU_GetCoreVoltageBoostPercent)
            })
                L($"  {name,-28} 0x{id:X8}  {(api.Has(id) ? "present" : "NOT PRESENT")}");

            var gpus = api.EnumGpus(out string? enumError);
            if (enumError != null)
            {
                summary.Error = enumError;
                L(enumError);
                return Save(summary, r);
            }
            L($"Physical GPUs: {gpus.Count}");

            foreach (var g in gpus)
            {
                var res = new ProbeGpuResult { Name = g.Name.Length > 0 ? g.Name : "NVIDIA GPU" };
                summary.Gpus.Add(res);
                L();
                L(new string('=', 78));
                L($"GPU: {res.Name}   PCI {g.DeviceId:X8} subsys {g.SubSystemId:X8} bus {g.BusId}");
                var nv = nvmlLookup?.Invoke(g.DeviceId >> 16, g.SubSystemId);
                if (nv != null) L($"NVML for comparison: core offset {Fmt(nv.Value.coreOffset)} MHz, core clock now {Fmt(nv.Value.coreClock)} MHz");
                L(new string('=', 78));
                ProbeGpu(api, g, res, L);
            }
            return Save(summary, r);
        }

        private static void ProbeGpu(NvApi api, NvApi.PhysicalGpu g, ProbeGpuResult res, Action<string> L)
        {
            var problems = new List<string>();

            // 1. Which curve points exist (the mask).
            byte[]? mask = null;
            int rc = TryVersions(api, NvApi.ID_GPU_GetClockBoostMask, g.Handle, MASK_SIZE, MASK_VER, null, out byte[] maskData, out int maskVer, L, "GetClockBoostMask");
            var gpuBits = new List<int>();
            var memBits = new List<int>();
            if (rc == NvApi.NVAPI_OK)
            {
                mask = maskData.Skip(4).Take(16).ToArray();
                for (int i = 0; i < 128; i++)
                {
                    uint word = BitConverter.ToUInt32(mask, (i / 32) * 4);
                    if (((word >> (i % 32)) & 1) == 0) continue;
                    if (i < GPU_POINTS) gpuBits.Add(i); else if (i < GPU_POINTS + MEM_POINTS) memBits.Add(i - GPU_POINTS);
                }
                res.MaskOk = gpuBits.Count > 0;
                L($"  mask words: {string.Join(" ", Enumerable.Range(0, 4).Select(i => BitConverter.ToUInt32(mask, i * 4).ToString("X8")))}");
                L($"  GPU points in mask: {gpuBits.Count} ({Ranges(gpuBits)}), memory points: {memBits.Count}");
                if (gpuBits.Count == 0) problems.Add("the mask has no GPU points");
                if (gpuBits.Count == GPU_POINTS) problems.Add("every one of the 80 slots is used: this GPU may have more points than the published layout holds");
                Dump(L, "mask struct (first 160 bytes)", maskData, 0, 160);
            }
            else problems.Add("GetClockBoostMask failed");

            // 2. The curve itself: frequency and voltage per point.
            var points = new List<(int i, uint raw, uint uv)>();
            rc = TryVersions(api, NvApi.ID_GPU_GetVFPCurve, g.Handle, VFP_SIZE, VFP_VER, mask, out byte[] vfp, out _, L, "GetVFPCurve");
            double scale = 1;
            if (rc == NvApi.NVAPI_OK)
            {
                IEnumerable<int> idx = gpuBits.Count > 0 ? gpuBits : Enumerable.Range(0, GPU_POINTS);
                foreach (int i in idx)
                {
                    int o = HEADER + i * VFP_ENTRY;
                    uint raw = BitConverter.ToUInt32(vfp, o + 4);
                    uint uv = BitConverter.ToUInt32(vfp, o + 8);
                    if (raw == 0 && uv == 0) continue;
                    points.Add((i, raw, uv));
                }
                scale = PickScale(points.Select(p => (double)p.raw).ToList(), out string scaleNote);
                L($"  frequency units: {scaleNote}");
                L("   idx   raw freq   MHz (/1000)   MHz (/2000)   voltage mV");
                foreach (var p in points)
                    L($"  {p.i,4} {p.raw,10} {p.raw / 1000.0,12:0.0} {p.raw / 2000.0,13:0.0} {p.uv / 1000.0,12:0.0}");
                Dump(L, "VFP header + first 4 entries", vfp, 0, HEADER + 4 * VFP_ENTRY);

                var mhz = points.Select(p => p.raw / (1000.0 * scale)).ToList();
                var mv = points.Select(p => p.uv / 1000.0).ToList();
                res.Points = points.Count;
                if (points.Count > 0)
                {
                    res.MinMhz = Math.Round(mhz.Min()); res.MaxMhz = Math.Round(mhz.Max());
                    res.MinMv = Math.Round(mv.Min()); res.MaxMv = Math.Round(mv.Max());
                }
                bool countOk = points.Count >= 10;
                bool mvOk = mv.Count > 0 && mv.All(v => v >= 400 && v <= 1300);
                bool mhzOk = mhz.Count > 0 && mhz.All(v => v >= 100 && v <= 4500);
                bool rising = Rising(mv) && Rising(mhz);
                res.CurveOk = countOk && mvOk && mhzOk && rising;
                if (!countOk) problems.Add($"only {points.Count} curve points decoded");
                if (!mvOk) problems.Add("voltages outside 400–1300 mV");
                if (!mhzOk) problems.Add("clocks outside 100–4500 MHz");
                if (!rising) problems.Add("voltage or clock goes down along the curve");
            }
            else problems.Add("GetVFPCurve failed");

            // 3. The current per-point offsets.
            rc = TryVersions(api, NvApi.ID_GPU_GetClockBoostTable, g.Handle, TABLE_SIZE, TABLE_VER, mask, out byte[] table, out _, L, "GetClockBoostTable");
            if (rc == NvApi.NVAPI_OK)
            {
                var deltas = new List<(int i, int raw)>();
                IEnumerable<int> idx = gpuBits.Count > 0 ? gpuBits : Enumerable.Range(0, GPU_POINTS);
                foreach (int i in idx)
                    deltas.Add((i, BitConverter.ToInt32(table, HEADER + i * DELTA_ENTRY + 20)));
                var distinct = deltas.Select(d => d.raw).Distinct().ToList();
                L($"  per-point offsets: {distinct.Count} distinct raw value(s): {string.Join(", ", distinct.Take(12).Select(v => $"{v} (= {v / (1000.0 * scale):+0;-0;0} MHz)"))}");
                Dump(L, "boost table header + first 4 deltas", table, 0, HEADER + 4 * DELTA_ENTRY);
                res.TableOk = deltas.All(d => Math.Abs(d.raw / (1000.0 * scale)) <= 2000);
                if (!res.TableOk) problems.Add("per-point offsets look implausible (beyond ±2000 MHz)");
            }
            else problems.Add("GetClockBoostTable failed");

            // 4. Live voltage and the voltage-boost setting.
            rc = TryVersions(api, NvApi.ID_GPU_GetCurrentVoltage, g.Handle, VOLT_SIZE, VOLT_VER, null, out byte[] volt, out _, L, "GetCurrentVoltage");
            if (rc == NvApi.NVAPI_OK)
            {
                double mvNow = BitConverter.ToUInt32(volt, 16) / 1000.0;
                L($"  core voltage now: {mvNow:0.0} mV");
                res.VoltageMv = Math.Round(mvNow);
                res.VoltageOk = mvNow >= 400 && mvNow <= 1300;
                if (!res.VoltageOk) problems.Add($"live voltage reads {mvNow:0} mV");
                Dump(L, "voltage struct (first 32 bytes)", volt, 0, 32);
            }
            rc = TryVersions(api, NvApi.ID_GPU_GetCoreVoltageBoostPercent, g.Handle, BOOST_SIZE, BOOST_VER, null, out byte[] boost, out _, L, "GetCoreVoltageBoostPercent");
            if (rc == NvApi.NVAPI_OK) L($"  voltage boost setting: {BitConverter.ToInt32(boost, 4)} %");

            // 5. Point lock and boost ranges: recorded raw for later analysis.
            rc = TryVersions(api, NvApi.ID_GPU_GetClockBoostLock, g.Handle, LOCK_SIZE, LOCK_VER, null, out byte[] lck, out _, L, "GetClockBoostLock");
            if (rc == NvApi.NVAPI_OK)
            {
                uint count = BitConverter.ToUInt32(lck, 8);
                L($"  lock entries: {count}");
                Dump(L, "lock struct (first 64 bytes)", lck, 0, 64);
            }
            rc = TryVersions(api, NvApi.ID_GPU_GetClockBoostRanges, g.Handle, RANGES_SIZE, RANGES_VER, null, out byte[] ranges, out _, L, "GetClockBoostRanges");
            if (rc == NvApi.NVAPI_OK) Dump(L, "ranges struct (first 192 bytes)", ranges, 0, 192);

            bool ready = res.MaskOk && res.CurveOk && res.TableOk;
            res.Verdict = ready
                ? $"Curve readable: {res.Points} points, {res.MinMv}–{res.MaxMv} mV, {res.MinMhz}–{res.MaxMhz} MHz."
                : "Curve not confirmed: " + string.Join("; ", problems) + ".";
            L("");
            L("VERDICT: " + res.Verdict);
        }

        /// <summary>
        /// Tries the published version first, then versions 2 and 3 with the same size. A wrong version
        /// is refused by the driver (status -9) without doing anything, which makes it a safe check.
        /// </summary>
        private static int TryVersions(NvApi api, uint id, IntPtr gpu, int size, int firstVersion, byte[]? prefill,
                                       out byte[] data, out int usedVersion, Action<string> L, string name)
        {
            L("");
            L($"-- {name} (0x{id:X8}), {size} bytes (0x{size:X})");
            data = Array.Empty<byte>();
            usedVersion = firstVersion;
            int last = -3;
            foreach (int v in new[] { firstVersion, 1, 2, 3 }.Distinct())
            {
                int rc;
                try { rc = api.ReadStruct(id, gpu, size, v, prefill, out data); }
                catch (Exception ex) { L($"  version {v}: exception {ex.GetType().Name}: {ex.Message}"); return -1; }
                L($"  version {v}: {api.Describe(rc)}");
                last = rc;
                if (rc == NvApi.NVAPI_OK) { usedVersion = v; return rc; }
                if (rc != -9) break; // only a version mismatch is worth another try
            }
            return last;
        }

        /// <summary>Graphics clocks may be stored in kHz or in half-kHz units; pick the one that gives real clocks.</summary>
        private static double PickScale(List<double> raw, out string note)
        {
            var nonZero = raw.Where(v => v > 0).OrderBy(v => v).ToList();
            if (nonZero.Count == 0) { note = "no clocks decoded"; return 1; }
            double median = nonZero[nonZero.Count / 2];
            bool asKhz = median / 1000 is >= 200 and <= 4500;
            bool asHalf = median / 2000 is >= 200 and <= 4500;
            if (asHalf && (!asKhz || median / 1000 > 4500)) { note = $"half-kHz (median {median / 2000:0} MHz)"; return 2; }
            if (asKhz && asHalf)
            {
                note = $"ambiguous: {median / 1000:0} MHz as kHz or {median / 2000:0} MHz as half-kHz; compare with the live clock";
                return median / 1000 > 3200 ? 2 : 1;
            }
            note = asKhz ? $"kHz (median {median / 1000:0} MHz)" : $"neither unit gives a real clock (median raw {median:0})";
            return 1;
        }

        private static bool Rising(List<double> v)
        {
            for (int i = 1; i < v.Count; i++) if (v[i] + 0.5 < v[i - 1]) return false;
            return true;
        }

        private static string Ranges(List<int> bits)
        {
            if (bits.Count == 0) return "none";
            var parts = new List<string>();
            int start = bits[0], prev = bits[0];
            foreach (int b in bits.Skip(1).Append(int.MinValue))
            {
                if (b == prev + 1) { prev = b; continue; }
                parts.Add(start == prev ? $"{start}" : $"{start}–{prev}");
                start = prev = b;
            }
            return string.Join(", ", parts);
        }

        private static void Dump(Action<string> L, string title, byte[] data, int from, int length)
        {
            L($"  raw {title}:");
            int end = Math.Min(data.Length, from + length);
            for (int o = from; o < end; o += 16)
            {
                var bytes = data.Skip(o).Take(Math.Min(16, end - o)).Select(b => b.ToString("X2"));
                L($"    {o:X4}: {string.Join(" ", bytes)}");
            }
        }

        private static string Fmt(double? v) => v.HasValue ? v.Value.ToString("0", CultureInfo.InvariantCulture) : "–";
        private static string Fmt(int? v) => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "–";

        private static ProbeSummary Save(ProbeSummary summary, StringBuilder r)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                string path = Path.Combine(AppSettings.Folder, $"curve-diagnostic_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.txt");
                File.WriteAllText(path, r.ToString(), new UTF8Encoding(true));
                summary.ReportPath = path;
            }
            catch (Exception ex)
            {
                summary.Error = (summary.Error == null ? "" : summary.Error + " ") + "Couldn't save the report: " + ex.Message;
            }
            return summary;
        }
    }
}
