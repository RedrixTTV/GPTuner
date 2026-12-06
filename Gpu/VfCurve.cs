using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace GPTuner.Gpu
{
    /// <summary>One point of the voltage/frequency curve.</summary>
    public sealed class VfPoint
    {
        public int Index { get; set; }
        public int Mv { get; set; }
        public int StockMhz { get; set; }
        public int DeltaMhz { get; set; }
    }

    /// <summary>A per-point offset, keyed by voltage so it carries across reads, profiles and Afterburner files.</summary>
    public sealed class CurveDelta
    {
        public int Mv { get; set; }
        public int Mhz { get; set; }

        public CurveDelta() { }
        public CurveDelta(int mv, int mhz) { Mv = mv; Mhz = mhz; }
    }

    public static class VfStatus
    {
        public const string Unavailable = "unavailable"; // no NVAPI curve on this card/driver
        public const string NeedsTest = "needsTest";     // reads fine; self-test not yet run for this driver
        public const string Ready = "ready";
        public const string Failed = "failed";           // self-test or a write check failed: editing stays off
    }

    /// <summary>What the self-test learned about this card and driver, saved so it only runs once.</summary>
    public sealed class VfCalibration
    {
        public string Signature { get; set; } = "";
        public double Scale { get; set; } = 1;            // raw units per kHz (1 = kHz, 2 = half-kHz)
        public bool CurveIncludesOffsets { get; set; }    // GetVFPCurve reports stock + offset
    }

    /// <summary>
    /// Per-point voltage/frequency curve editing through NVAPI, built so a wrong layout can't do harm:
    ///  • every write starts from the exact structure the driver returned and changes only offset fields;
    ///  • a one-time self-test lowers a single point by 15 MHz (always safe), checks the driver stored
    ///    exactly that and nothing else, learns the units, then restores the original;
    ///  • every later write is read back; on any mismatch the curve is reset to stock and editing is
    ///    switched off.
    /// </summary>
    public sealed class VfCurve
    {
        private const int MASK_SIZE = 0x182C, VFP_SIZE = 0x1C28, TABLE_SIZE = 0x2420, LOCK_SIZE = 0x30C;
        private const int VOLT_SIZE = 140, BOOST_SIZE = 40;
        private const int HEADER = 68, GPU_POINTS = 80, VFP_ENTRY = 28, DELTA_ENTRY = 36, DELTA_FIELD = 20;
        private const int PS20_V2_SIZE = 0x1CF8, PS20_V1_SIZE = 0x1C94;

        /// <summary>All NVAPI calls go through this lock: they come from the UI and the sampler thread.</summary>
        public static readonly object Gate = new object();

        private readonly NvApi api;
        private readonly IntPtr gpu;
        private readonly int maxClockHint;
        private byte[] mask = new byte[16];
        private List<int> pointIndexes = new List<int>();
        private VfCalibration? cal;
        private int maskVer = 1, vfpVer = 1, tableVer = 1, lockVer = 2, voltVer = 1, boostVer = 1;

        public string Status { get; private set; } = VfStatus.Unavailable;
        public string Reason { get; private set; } = "";
        public string Signature { get; }
        public List<VfPoint> Points { get; private set; } = new List<VfPoint>();
        public bool CanLock { get; private set; }
        public int? LockedMv { get; private set; }
        public bool CanVoltageBoost { get; private set; }
        public int? VoltageBoost { get; private set; }
        public VfCalibration? Calibration => cal;

        private VfCurve(NvApi api, IntPtr gpu, string signature, int maxClockHint)
        {
            this.api = api;
            this.gpu = gpu;
            Signature = signature;
            this.maxClockHint = maxClockHint;
        }

        /// <summary>Finds the NVAPI GPU matching an NVML GPU (by PCI IDs and bus) and checks the curve can be read.</summary>
        public static VfCurve? Open(NvApi api, NvmlGpu nv, string driverVersion, VfCalibration? saved)
        {
            if (!api.Ready) return null;
            List<NvApi.PhysicalGpu> list;
            lock (Gate) list = api.EnumGpus(out _);
            uint wantDev = (nv.PciDevice << 16) | nv.PciVendor;
            var match = list.Where(g => g.DeviceId == wantDev).ToList();
            var pick = match.FirstOrDefault(g => g.SubSystemId == nv.PciSubsys && g.BusId == nv.PciBus)
                       ?? match.FirstOrDefault(g => g.SubSystemId == nv.PciSubsys)
                       ?? match.FirstOrDefault();
            if (pick == null) return null;

            string sig = $"{driverVersion}|{wantDev:X8}|{nv.PciSubsys:X8}";
            var c = new VfCurve(api, pick.Handle, sig, nv.Limits.ClockMax);
            c.Init(saved);
            return c;
        }

        private void Init(VfCalibration? saved)
        {
            lock (Gate)
            {
                if (!ReadMask(out string why)) { Status = VfStatus.Unavailable; Reason = why; return; }
                if (!ReadCurve(out var vfp, out why) || !ReadTable(out var table, out why)) { Status = VfStatus.Unavailable; Reason = why; return; }

                if (saved != null && saved.Signature == Signature)
                {
                    cal = saved;
                    Status = VfStatus.Ready;
                    Reason = "";
                }
                else
                {
                    Status = VfStatus.NeedsTest;
                    Reason = "A one-time self-test is needed before the curve can be edited on this card and driver.";
                }
                BuildPoints(vfp, table);
                ReadExtras();
            }
        }

        // ---------- Reading ----------

        private bool ReadMask(out string why)
        {
            int rc = Read(NvApi.ID_GPU_GetClockBoostMask, MASK_SIZE, ref maskVer, null, out var data);
            if (rc != NvApi.NVAPI_OK) { why = "The driver doesn't offer the curve (" + api.Describe(rc) + ")."; return false; }
            mask = data.Skip(4).Take(16).ToArray();
            pointIndexes = new List<int>();
            for (int i = 0; i < GPU_POINTS; i++)
                if (((BitConverter.ToUInt32(mask, (i / 32) * 4) >> (i % 32)) & 1) != 0) pointIndexes.Add(i);
            if (pointIndexes.Count < 10) { why = $"The driver reports only {pointIndexes.Count} curve points."; return false; }
            why = "";
            return true;
        }

        private bool ReadCurve(out byte[] vfp, out string why)
        {
            int rc = Read(NvApi.ID_GPU_GetVFPCurve, VFP_SIZE, ref vfpVer, mask, out vfp);
            if (rc != NvApi.NVAPI_OK) { why = "Couldn't read the curve (" + api.Describe(rc) + ")."; return false; }
            byte[] data = vfp;
            var mv = pointIndexes.Select(i => BitConverter.ToUInt32(data, HEADER + i * VFP_ENTRY + 8) / 1000.0).ToList();
            if (mv.Any(v => v < 400 || v > 1300)) { why = "The curve's voltages don't look right for this layout."; return false; }
            for (int k = 1; k < mv.Count; k++)
                if (mv[k] + 0.5 < mv[k - 1]) { why = "The curve's voltages aren't in order for this layout."; return false; }
            why = "";
            return true;
        }

        private bool ReadTable(out byte[] table, out string why)
        {
            int rc = Read(NvApi.ID_GPU_GetClockBoostTable, TABLE_SIZE, ref tableVer, mask, out table);
            if (rc != NvApi.NVAPI_OK) { why = "Couldn't read the per-point offsets (" + api.Describe(rc) + ")."; return false; }
            why = "";
            return true;
        }

        private int RawFreq(byte[] vfp, int i) => (int)BitConverter.ToUInt32(vfp, HEADER + i * VFP_ENTRY + 4);
        private int RawDelta(byte[] table, int i) => BitConverter.ToInt32(table, HEADER + i * DELTA_ENTRY + DELTA_FIELD);
        private static void SetRawDelta(byte[] table, int i, int raw) => BitConverter.GetBytes(raw).CopyTo(table, HEADER + i * DELTA_ENTRY + DELTA_FIELD);

        private void BuildPoints(byte[] vfp, byte[] table)
        {
            double scale = cal?.Scale ?? GuessScale(vfp);
            var pts = new List<VfPoint>();
            foreach (int i in pointIndexes)
            {
                int delta = (int)Math.Round(RawDelta(table, i) / (1000.0 * scale));
                int freq = (int)Math.Round(RawFreq(vfp, i) / (1000.0 * scale));
                pts.Add(new VfPoint
                {
                    Index = i,
                    Mv = (int)Math.Round(BitConverter.ToUInt32(vfp, HEADER + i * VFP_ENTRY + 8) / 1000.0),
                    StockMhz = cal != null && cal.CurveIncludesOffsets ? freq - delta : freq,
                    DeltaMhz = delta
                });
            }
            Points = pts;
        }

        /// <summary>Before the self-test: the unit that puts the top of the curve nearest the card's max clock.</summary>
        private double GuessScale(byte[] vfp)
        {
            double top = pointIndexes.Select(i => (double)RawFreq(vfp, i)).DefaultIfEmpty(0).Max();
            if (maxClockHint <= 0 || top <= 0) return 1;
            double e1 = Math.Abs(top / 1000.0 - maxClockHint), e2 = Math.Abs(top / 2000.0 - maxClockHint);
            return e2 < e1 ? 2 : 1;
        }

        private void ReadExtras()
        {
            int rc = Read(NvApi.ID_GPU_GetClockBoostLock, LOCK_SIZE, ref lockVer, null, out var lk);
            CanLock = rc == NvApi.NVAPI_OK && BitConverter.ToUInt32(lk, 8) >= 1 && BitConverter.ToUInt32(lk, 8) <= 32;
            if (CanLock)
            {
                uint mode = BitConverter.ToUInt32(lk, 12 + 8);
                uint uv = BitConverter.ToUInt32(lk, 12 + 16);
                LockedMv = mode == 3 && uv > 0 ? (int)Math.Round(uv / 1000.0) : (int?)null;
            }
            rc = Read(NvApi.ID_GPU_GetCoreVoltageBoostPercent, BOOST_SIZE, ref boostVer, null, out var b);
            CanVoltageBoost = rc == NvApi.NVAPI_OK && BitConverter.ToInt32(b, 4) is >= 0 and <= 100;
            VoltageBoost = CanVoltageBoost ? BitConverter.ToInt32(b, 4) : (int?)null;
        }

        /// <summary>Re-reads the curve (e.g. after another program changed it).</summary>
        public void Refresh()
        {
            if (Status == VfStatus.Unavailable) return;
            lock (Gate)
            {
                if (ReadCurve(out var vfp, out _) && ReadTable(out var table, out _)) BuildPoints(vfp, table);
                ReadExtras();
            }
        }

        /// <summary>Re-reads only the voltage boost and voltage lock (cheap, for verification).</summary>
        public void RefreshExtras()
        {
            if (Status == VfStatus.Unavailable) return;
            lock (Gate) ReadExtras();
        }

        /// <summary>Live core voltage in mV, or null when the driver doesn't report it plausibly.</summary>
        public double? ReadVoltageMv()
        {
            lock (Gate)
            {
                int rc = Read(NvApi.ID_GPU_GetCurrentVoltage, VOLT_SIZE, ref voltVer, null, out var v);
                if (rc != NvApi.NVAPI_OK) return null;
                double mv = BitConverter.ToUInt32(v, 16) / 1000.0;
                return mv >= 400 && mv <= 1300 ? Math.Round(mv, 1) : (double?)null;
            }
        }

        /// <summary>
        /// Estimates the core voltage from the live clock: the GPU runs the lowest curve point that
        /// reaches the clock it is at. <paramref name="globalOffset"/> is the NVML core offset (0 with a
        /// custom curve). Null when idle or when the curve isn't known.
        /// </summary>
        public int? EstimateVoltageMv(double coreMhz, int globalOffset)
        {
            var pts = Points;
            if (pts.Count == 0 || coreMhz < 400) return null;
            foreach (var p in pts.OrderBy(p => p.Mv))
                if (p.StockMhz + p.DeltaMhz + globalOffset >= coreMhz - 8) return p.Mv;
            return pts.Max(p => p.Mv);
        }

        public uint? ReadFanRpm()
        {
            lock (Gate) return api.FanRpm(gpu);
        }

        /// <summary>
        /// P0 graphics and memory offsets in kHz from NVIDIA's public GetPstates20 — the same units
        /// MSI Afterburner saves (CoreClkBoost / MemClkBoost). Used to check what NVML actually applied.
        /// </summary>
        public (int? coreKhz, int? memKhz) ReadPstateDeltas()
        {
            lock (Gate)
            {
                foreach (var (size, ver) in new[] { (PS20_V2_SIZE, 3), (PS20_V2_SIZE, 2), (PS20_V1_SIZE, 1) })
                {
                    if (api.ReadStruct(NvApi.ID_GPU_GetPstates20, gpu, size, ver, null, out var d) != NvApi.NVAPI_OK) continue;
                    uint numPstates = BitConverter.ToUInt32(d, 8), numClocks = BitConverter.ToUInt32(d, 12);
                    if (numPstates == 0 || numPstates > 16 || numClocks > 8) return (null, null);
                    int? core = null, mem = null;
                    for (int p = 0; p < numPstates; p++)
                    {
                        int ps = 20 + p * 456;
                        if (BitConverter.ToUInt32(d, ps) != 0) continue; // P0 only
                        for (int c = 0; c < numClocks; c++)
                        {
                            int ce = ps + 8 + c * 44;
                            uint domain = BitConverter.ToUInt32(d, ce);
                            int delta = BitConverter.ToInt32(d, ce + 12);
                            if (domain == 0) core = delta;
                            else if (domain == 4) mem = delta;
                        }
                    }
                    return (core, mem);
                }
                return (null, null);
            }
        }

        // ---------- Core/memory offsets through NVAPI P-states (fallback when NVML can't) ----------

        private int ps20Size, ps20Ver;

        /// <summary>Reads the P0 offset, its range and whether it's editable. kHz in, MHz out.</summary>
        private bool ReadPstateEntry(uint domain, out int deltaMhz, out int minMhz, out int maxMhz, out string error)
        {
            deltaMhz = minMhz = maxMhz = 0;
            error = "";
            foreach (var (size, ver) in new[] { (PS20_V2_SIZE, 3), (PS20_V2_SIZE, 2), (PS20_V1_SIZE, 1) })
            {
                int rc = api.ReadStruct(NvApi.ID_GPU_GetPstates20, gpu, size, ver, null, out var d);
                if (rc != NvApi.NVAPI_OK) { error = "GetPstates20 " + api.Describe(rc); continue; }
                ps20Size = size; ps20Ver = ver;
                uint numPstates = BitConverter.ToUInt32(d, 8), numClocks = BitConverter.ToUInt32(d, 12);
                if (numPstates == 0 || numPstates > 16 || numClocks > 8) { error = "the P-state table looks wrong."; return false; }
                for (int p = 0; p < numPstates; p++)
                {
                    int ps = 20 + p * 456;
                    if (BitConverter.ToUInt32(d, ps) != 0) continue; // P0 only
                    for (int c = 0; c < numClocks; c++)
                    {
                        int ce = ps + 8 + c * 44;
                        if (BitConverter.ToUInt32(d, ce) != domain) continue;
                        if (BitConverter.ToUInt32(d, ce + 8) == 0) { error = "the driver marks this offset read-only."; return false; }
                        deltaMhz = (int)Math.Round(BitConverter.ToInt32(d, ce + 12) / 1000.0);
                        minMhz = (int)Math.Round(BitConverter.ToInt32(d, ce + 16) / 1000.0);
                        maxMhz = (int)Math.Round(BitConverter.ToInt32(d, ce + 20) / 1000.0);
                        return true;
                    }
                }
                error = "P0 has no " + (domain == 0 ? "graphics" : "memory") + " clock entry.";
                return false;
            }
            return false;
        }

        /// <summary>
        /// Sets one P0 offset with a minimal SetPstates20 structure (one P-state, one clock), then reads it
        /// back. On a mismatch the old value is put back.
        /// </summary>
        private string? WritePstateEntry(uint domain, int mhz)
        {
            if (!ReadPstateEntry(domain, out int before, out int min, out int max, out string why)) return why;
            if (max > min) mhz = Math.Clamp(mhz, min, max);
            string? Send(int value)
            {
                var b = new byte[ps20Size];
                BitConverter.GetBytes((uint)ps20Size | ((uint)ps20Ver << 16)).CopyTo(b, 0);
                BitConverter.GetBytes(1u).CopyTo(b, 8);       // numPstates
                BitConverter.GetBytes(1u).CopyTo(b, 12);      // numClocks
                BitConverter.GetBytes(0u).CopyTo(b, 16);      // numBaseVoltages
                BitConverter.GetBytes(0u).CopyTo(b, 20);      // pstateId = P0
                BitConverter.GetBytes(domain).CopyTo(b, 28);  // clock domain
                BitConverter.GetBytes(value * 1000).CopyTo(b, 40); // freqDelta_kHz.value
                int rc = api.WriteStruct(NvApi.ID_GPU_SetPstates20, gpu, b);
                return rc == NvApi.NVAPI_OK ? null : "SetPstates20 " + api.Describe(rc);
            }
            string? err = Send(mhz);
            if (err != null) return err;
            if (!ReadPstateEntry(domain, out int after, out _, out _, out why)) return "couldn't read the offset back: " + why;
            if (Math.Abs(after - mhz) > 1)
            {
                Send(before);
                return $"the driver kept {after} MHz instead of {mhz} MHz, so the old value was restored.";
            }
            return null;
        }

        /// <summary>A P0 clock domain beyond core and memory, as the driver describes it.</summary>
        public sealed class ClockDomainInfo
        {
            public uint Domain { get; set; }
            public string Name { get; set; } = "";
            public bool Editable { get; set; }
            public int OffsetMhz { get; set; }
            public int MinMhz { get; set; }
            public int MaxMhz { get; set; }
        }

        public static string DomainName(uint d) => d switch
        {
            0 => "Graphics",
            4 => "Memory",
            7 => "Processor",
            8 => "Video",
            _ => "Clock domain " + d
        };

        /// <summary>
        /// Every clock domain the driver lists for P0 other than graphics and memory (those have their
        /// own sliders), with whether the driver lets it be offset and by how much. Read-only.
        /// </summary>
        public List<ClockDomainInfo> ReadExtraDomains()
        {
            var list = new List<ClockDomainInfo>();
            lock (Gate)
            {
                foreach (var (size, ver) in new[] { (PS20_V2_SIZE, 3), (PS20_V2_SIZE, 2), (PS20_V1_SIZE, 1) })
                {
                    if (api.ReadStruct(NvApi.ID_GPU_GetPstates20, gpu, size, ver, null, out var d) != NvApi.NVAPI_OK) continue;
                    uint numPstates = BitConverter.ToUInt32(d, 8), numClocks = BitConverter.ToUInt32(d, 12);
                    if (numPstates == 0 || numPstates > 16 || numClocks > 8) return list;
                    for (int p = 0; p < numPstates; p++)
                    {
                        int ps = 20 + p * 456;
                        if (BitConverter.ToUInt32(d, ps) != 0) continue;
                        for (int c = 0; c < numClocks; c++)
                        {
                            int ce = ps + 8 + c * 44;
                            uint dom = BitConverter.ToUInt32(d, ce);
                            if (dom == 0 || dom == 4 || dom >= 32) continue;
                            int min = (int)Math.Round(BitConverter.ToInt32(d, ce + 16) / 1000.0);
                            int max = (int)Math.Round(BitConverter.ToInt32(d, ce + 20) / 1000.0);
                            list.Add(new ClockDomainInfo
                            {
                                Domain = dom,
                                Name = DomainName(dom),
                                // Editable only when the driver says so AND gives a real range.
                                Editable = BitConverter.ToUInt32(d, ce + 8) != 0 && max > min,
                                OffsetMhz = (int)Math.Round(BitConverter.ToInt32(d, ce + 12) / 1000.0),
                                MinMhz = min,
                                MaxMhz = max
                            });
                        }
                    }
                    return list;
                }
            }
            return list;
        }

        /// <summary>Sets one extra domain's P0 offset (clamped to the driver's range, read back, restored on mismatch).</summary>
        public string? SetDomainOffset(uint domain, int mhz)
        {
            if (domain == 0 || domain == 4) return "use the core and memory sliders for this domain.";
            lock (Gate) return WritePstateEntry(domain, mhz);
        }

        public IClockOffsetBackend OffsetBackend() => new PstateBackend(this);

        private sealed class PstateBackend : IClockOffsetBackend
        {
            private readonly VfCurve c;
            public PstateBackend(VfCurve c) { this.c = c; }
            public string Name => "NVAPI P-states";

            public bool TryRead(bool memory, out int offsetMhz, out int minMhz, out int maxMhz, out string? error)
            {
                lock (Gate)
                {
                    bool ok = c.ReadPstateEntry(memory ? 4u : 0u, out offsetMhz, out minMhz, out maxMhz, out string e);
                    error = ok ? null : e;
                    return ok;
                }
            }

            public string? Write(bool memory, int offsetMhz)
            {
                lock (Gate) return c.WritePstateEntry(memory ? 4u : 0u, offsetMhz);
            }
        }

        // ---------- Self-test ----------

        /// <summary>
        /// Lowers one mid-curve point by 15 MHz for a moment (a lower clock is always safe), checks the
        /// driver stored exactly that and nothing else, learns the units, then restores the original.
        /// </summary>
        public string? SelfTest()
        {
            lock (Gate)
            {
                if (Status == VfStatus.Unavailable) return Reason;
                if (!ReadCurve(out var vfpBefore, out string why) || !ReadTable(out var original, out why)) return Fail(why);

                double scale = GuessScale(vfpBefore);
                double top = pointIndexes.Max(i => RawFreq(vfpBefore, i)) / (1000.0 * scale);
                if (maxClockHint > 0 && Math.Abs(top - maxClockHint) > maxClockHint * 0.25)
                    return Fail($"The curve's top ({top:0} MHz) is far from the card's maximum clock ({maxClockHint} MHz), so the units can't be trusted.");

                int t = pointIndexes[pointIndexes.Count / 2];
                int origRaw = RawDelta(original, t);
                int stepRaw = (int)Math.Round(-15 * 1000 * scale);
                var test = (byte[])original.Clone();
                SetRawDelta(test, t, origRaw + stepRaw);

                int rc = api.WriteStruct(NvApi.ID_GPU_SetClockBoostTable, gpu, test);
                if (rc != NvApi.NVAPI_OK) return Fail("The driver refused the test write (" + api.Describe(rc) + "). Nothing was changed.");

                string? problem = null;
                bool includes = false;
                if (!ReadTable(out var after, out why)) problem = why;
                else
                {
                    if (RawDelta(after, t) != origRaw + stepRaw) problem = "The driver didn't store the test offset where expected.";
                    else if (pointIndexes.Any(i => i != t && RawDelta(after, i) != RawDelta(original, i))) problem = "The test write changed other points too.";
                    else if (ReadCurve(out var vfpAfter, out why))
                    {
                        int moved = RawFreq(vfpAfter, t) - RawFreq(vfpBefore, t);
                        double movedMhz = moved / (1000.0 * scale);
                        if (Math.Abs(movedMhz + 15) <= 8) includes = true;
                        else if (Math.Abs(movedMhz) <= 1) includes = false;
                        else problem = $"The curve moved {movedMhz:0.#} MHz for a −15 MHz test, so the units don't match.";
                    }
                    else problem = why;
                }

                // Always put the original back and check it.
                rc = api.WriteStruct(NvApi.ID_GPU_SetClockBoostTable, gpu, original);
                if (rc != NvApi.NVAPI_OK || !ReadTable(out var restored, out _) || pointIndexes.Any(i => RawDelta(restored, i) != RawDelta(original, i)))
                {
                    ZeroAll();
                    return Fail("The original curve couldn't be restored exactly, so all points were reset to stock.");
                }
                if (problem != null) return Fail(problem + " The original curve was restored.");

                cal = new VfCalibration { Signature = Signature, Scale = scale, CurveIncludesOffsets = includes };
                Status = VfStatus.Ready;
                Reason = "";
                BuildPoints(vfpBefore, original);
                return null;
            }
        }

        // ---------- Writing ----------

        /// <summary>
        /// Applies per-point offsets (matched by voltage; points not listed get 0). Null = stock curve.
        /// Returns null on success or the reason it failed (in which case the curve is back to stock).
        /// </summary>
        public string? Apply(IReadOnlyList<CurveDelta>? deltas, int minMhz, int maxMhz)
        {
            lock (Gate)
            {
                if (Status != VfStatus.Ready || cal == null) return deltas == null || deltas.Count == 0 ? null : "Curve editing isn't enabled on this card yet.";
                if (!ReadCurve(out var vfp, out string why) || !ReadTable(out var table, out why)) return why;

                var want = new Dictionary<int, int>();
                foreach (int i in pointIndexes)
                {
                    int mv = (int)Math.Round(BitConverter.ToUInt32(vfp, HEADER + i * VFP_ENTRY + 8) / 1000.0);
                    int mhz = 0;
                    if (deltas != null && deltas.Count > 0)
                    {
                        var near = deltas.OrderBy(d => Math.Abs(d.Mv - mv)).First();
                        if (Math.Abs(near.Mv - mv) <= 6) mhz = near.Mhz;
                    }
                    mhz = Math.Clamp(mhz, minMhz, maxMhz);
                    int raw = (int)Math.Round(mhz * 1000 * cal.Scale);
                    want[i] = raw;
                    SetRawDelta(table, i, raw);
                }

                int rc = api.WriteStruct(NvApi.ID_GPU_SetClockBoostTable, gpu, table);
                if (rc != NvApi.NVAPI_OK) return "The driver refused the curve (" + api.Describe(rc) + ").";

                if (!ReadTable(out var check, out why) || want.Any(kv => RawDelta(check, kv.Key) != kv.Value))
                {
                    ZeroAll();
                    Status = VfStatus.Failed;
                    Reason = "The curve the driver stored didn't match what was sent, so it was reset to stock and editing was turned off. Run the self-test again.";
                    cal = null;
                    return Reason;
                }
                if (ReadCurve(out var vfpNow, out _)) BuildPoints(vfpNow, check);
                return null;
            }
        }

        /// <summary>
        /// Read-only check: does the driver's curve hold exactly the per-point offsets these deltas map to?
        /// Returns (points checked, points that differ), or null when the curve can't be read.
        /// </summary>
        public (int total, int wrong)? VerifyCurve(IReadOnlyList<CurveDelta>? deltas, int minMhz, int maxMhz)
        {
            lock (Gate)
            {
                if (cal == null || !ReadCurve(out var vfp, out _) || !ReadTable(out var table, out _)) return null;
                int total = 0, wrong = 0;
                foreach (int i in pointIndexes)
                {
                    int mv = (int)Math.Round(BitConverter.ToUInt32(vfp, HEADER + i * VFP_ENTRY + 8) / 1000.0);
                    int mhz = 0;
                    if (deltas != null && deltas.Count > 0)
                    {
                        var near = deltas.OrderBy(d => Math.Abs(d.Mv - mv)).First();
                        if (Math.Abs(near.Mv - mv) <= 6) mhz = near.Mhz;
                    }
                    mhz = Math.Clamp(mhz, minMhz, maxMhz);
                    int raw = (int)Math.Round(mhz * 1000 * cal.Scale);
                    total++;
                    if (RawDelta(table, i) != raw) wrong++;
                }
                return (total, wrong);
            }
        }

        private void ZeroAll()
        {
            if (Read(NvApi.ID_GPU_GetClockBoostTable, TABLE_SIZE, ref tableVer, mask, out var t) != NvApi.NVAPI_OK) return;
            foreach (int i in pointIndexes) SetRawDelta(t, i, 0);
            api.WriteStruct(NvApi.ID_GPU_SetClockBoostTable, gpu, t);
        }

        /// <summary>Locks the GPU to one curve point's voltage (null unlocks). Checked against the live voltage.</summary>
        public string? SetLock(int? mv)
        {
            lock (Gate)
            {
                if (!CanLock) return "Voltage lock isn't available on this card or driver.";
                if (Read(NvApi.ID_GPU_GetClockBoostLock, LOCK_SIZE, ref lockVer, null, out var lk) != NvApi.NVAPI_OK) return "Couldn't read the lock state.";
                var buf = (byte[])lk.Clone();
                BitConverter.GetBytes(mv.HasValue ? 3u : 0u).CopyTo(buf, 12 + 8);
                BitConverter.GetBytes(mv.HasValue ? (uint)(mv.Value * 1000) : 0u).CopyTo(buf, 12 + 16);
                int rc = api.WriteStruct(NvApi.ID_GPU_SetClockBoostLock, gpu, buf);
                if (rc != NvApi.NVAPI_OK) return "The driver refused the lock (" + api.Describe(rc) + ").";
                if (Read(NvApi.ID_GPU_GetClockBoostLock, LOCK_SIZE, ref lockVer, null, out var back) != NvApi.NVAPI_OK
                    || BitConverter.ToUInt32(back, 12 + 8) != BitConverter.ToUInt32(buf, 12 + 8))
                {
                    api.WriteStruct(NvApi.ID_GPU_SetClockBoostLock, gpu, lk);
                    return "The lock didn't read back as set, so it was undone.";
                }
            }

            if (mv.HasValue)
            {
                // A real lock pulls the live voltage to the point within a moment.
                Thread.Sleep(1200);
                double? live = ReadVoltageMv();
                if (live.HasValue && Math.Abs(live.Value - mv.Value) > 40)
                {
                    SetLock(null);
                    CanLock = false;
                    return $"The voltage stayed at {live:0} mV instead of {mv} mV, so the lock was undone and turned off for this card.";
                }
            }
            LockedMv = mv;
            return null;
        }

        public string? SetVoltageBoost(int percent)
        {
            lock (Gate)
            {
                if (!CanVoltageBoost) return "Voltage boost isn't available on this card or driver.";
                if (Read(NvApi.ID_GPU_GetCoreVoltageBoostPercent, BOOST_SIZE, ref boostVer, null, out var b) != NvApi.NVAPI_OK) return "Couldn't read voltage boost.";
                int was = BitConverter.ToInt32(b, 4);
                percent = Math.Clamp(percent, 0, 100);
                if (was == percent) { VoltageBoost = percent; return null; }
                var buf = (byte[])b.Clone();
                BitConverter.GetBytes(percent).CopyTo(buf, 4);
                int rc = api.WriteStruct(NvApi.ID_GPU_SetCoreVoltageBoostPercent, gpu, buf);
                if (rc != NvApi.NVAPI_OK) return "The driver refused voltage boost (" + api.Describe(rc) + ").";
                if (Read(NvApi.ID_GPU_GetCoreVoltageBoostPercent, BOOST_SIZE, ref boostVer, null, out var back) != NvApi.NVAPI_OK
                    || BitConverter.ToInt32(back, 4) != percent)
                {
                    api.WriteStruct(NvApi.ID_GPU_SetCoreVoltageBoostPercent, gpu, b);
                    CanVoltageBoost = false;
                    return "Voltage boost didn't read back as set, so it was undone and turned off for this card.";
                }
                VoltageBoost = percent;
                return null;
            }
        }

        private string Fail(string why)
        {
            Status = VfStatus.Failed;
            Reason = why;
            cal = null;
            return why;
        }

        /// <summary>Reads a Get… structure, trying versions 1–3 once and remembering the one that worked.</summary>
        private int Read(uint id, int size, ref int version, byte[]? prefill, out byte[] data)
        {
            int rc = api.ReadStruct(id, gpu, size, version, prefill, out data);
            if (rc != -9) return rc;
            foreach (int v in new[] { 1, 2, 3 })
            {
                if (v == version) continue;
                rc = api.ReadStruct(id, gpu, size, v, prefill, out data);
                if (rc == NvApi.NVAPI_OK) { version = v; return rc; }
                if (rc != -9) return rc;
            }
            return rc;
        }
    }
}
