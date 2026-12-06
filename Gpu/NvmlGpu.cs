using System;
using System.Collections.Generic;
using System.Linq;

namespace GPTuner.Gpu
{
    /// <summary>What the driver allows this card to be set to. Read once when the GPU is opened.</summary>
    public sealed class GpuLimits
    {
        public bool CanCore { get; set; }
        /// <summary>Which driver interface carries the core offset ("NVML", "NVML clock offsets", "NVAPI P-states").</summary>
        public string CoreVia { get; set; } = "";
        /// <summary>Why the core offset can't be changed, when it can't.</summary>
        public string? CoreReason { get; set; }
        public int CoreMin { get; set; } = -500;
        public int CoreMax { get; set; } = 1000;

        public bool CanMem { get; set; }
        public string MemVia { get; set; } = "";
        public string? MemReason { get; set; }
        public int MemMin { get; set; } = -1000;
        public int MemMax { get; set; } = 3000;

        public bool CanPower { get; set; }
        public int PowerMinPct { get; set; } = 100;
        public int PowerMaxPct { get; set; } = 100;
        public double PowerDefaultW { get; set; }
        public double PowerMinW { get; set; }
        public double PowerMaxW { get; set; }

        public bool CanTemp { get; set; }
        public int TempMin { get; set; } = 65;
        public int TempMax { get; set; } = 90;
        public int TempDefault { get; set; } = 83;

        /// <summary>Clock range the curve editor works in (MHz).</summary>
        public bool CanLock { get; set; }
        public int ClockMin { get; set; } = 210;
        public int ClockMax { get; set; } = 3000;
        public int BoostClock { get; set; }

        /// <summary>Memory clock range lock (NVML locked memory clocks).</summary>
        public bool CanMemLock { get; set; }
        public int MemClockMin { get; set; }
        public int MemClockMax { get; set; }

        public bool CanFan { get; set; }
        public int FanCount { get; set; }
        public int FanMin { get; set; } = 30;
        public int FanMax { get; set; } = 100;
    }

    /// <summary>
    /// A second way to reach the core/memory offsets when NVML can't (older or newer drivers that dropped
    /// the VF offset calls). Values are MHz in the same raw units NVML uses.
    /// </summary>
    public interface IClockOffsetBackend
    {
        string Name { get; }
        bool TryRead(bool memory, out int offsetMhz, out int minMhz, out int maxMhz, out string? error);
        string? Write(bool memory, int offsetMhz);
    }

    /// <summary>One sample of everything the GPU reports. Missing sensors are null.</summary>
    public sealed class GpuSnapshot
    {
        public double? Temp { get; set; }
        public double? Usage { get; set; }
        public double? MemControllerLoad { get; set; }
        public double? VideoEngine { get; set; }
        public double? CoreClock { get; set; }
        public double? MemClock { get; set; }
        public double? VideoClock { get; set; }
        public double? PowerW { get; set; }
        public double? PowerPct { get; set; }
        public double? PowerLimitW { get; set; }
        public double? Fan { get; set; }
        public double? FanTarget { get; set; }
        public double? VramUsedMb { get; set; }
        public double? VramTotalMb { get; set; }
        public int? PState { get; set; }
        public int? CoreOffset { get; set; }
        public int? MemOffset { get; set; }
        public int? TempLimit { get; set; }
        public List<string> Limits { get; set; } = new List<string>();
        public double? Encoder { get; set; }
        public double? Decoder { get; set; }
        public double? PcieRxMBs { get; set; }
        public double? PcieTxMBs { get; set; }
        public double? EnergyWh { get; set; }
        public double? VramPct { get; set; }
        public double? VoltageMv { get; set; }
        /// <summary>Where VoltageMv came from: "NVAPI", "HWiNFO" or "estimate" (from the V/F curve and live clock).</summary>
        public string? VoltageSource { get; set; }
        public double? FanRpm { get; set; }
        /// <summary>Every fan's RPM that any source reported (a 3-fan card can show 3 even with 2 control channels).</summary>
        public List<double>? FanRpms { get; set; }
        public string? FanRpmSource { get; set; }
    }

    public sealed class DomainOffset
    {
        public uint Domain { get; set; }
        public int Mhz { get; set; }
    }

    public sealed class TuneValues
    {
        public int CoreOffset { get; set; }
        public int MemOffset { get; set; }
        public int PowerPct { get; set; } = 100;
        public int TempLimit { get; set; } = 83;

        /// <summary>Clock curve: highest clock the GPU may run (0 = no cap).</summary>
        public int MaxClock { get; set; }

        /// <summary>Clock curve: lowest clock the GPU is held at (0 = no floor).</summary>
        public int MinClock { get; set; }

        /// <summary>Per-point voltage/frequency offsets (null = no custom curve: the core offset applies).</summary>
        public List<CurveDelta>? CurveDeltas { get; set; }

        /// <summary>
        /// The V/F curve toggle. Off: the saved per-point curve is kept but ignored and only the core
        /// offset applies. Settings saved before this existed load as on.
        /// </summary>
        public bool CurveEnabled { get; set; } = true;

        /// <summary>Power limit in whole watts (0 = use PowerPct). Lets the exact board maximum be set, e.g. 357 W.</summary>
        public int PowerW { get; set; }

        /// <summary>P0 offsets for extra clock domains (processor, video…) the driver marks editable.</summary>
        public List<DomainOffset>? DomainOffsets { get; set; }

        /// <summary>True when a per-point curve should be on the card.</summary>
        public bool UsesCurve => CurveEnabled && CurveDeltas != null && CurveDeltas.Count > 0;

        /// <summary>Core voltage boost in % (null = leave as is).</summary>
        public int? VoltageBoost { get; set; }

        /// <summary>Memory clock range lock in MHz (0 = no limit).</summary>
        public int MemMaxClock { get; set; }
        public int MemMinClock { get; set; }

        public TuneValues Clone()
        {
            var c = (TuneValues)MemberwiseClone();
            c.CurveDeltas = CurveDeltas?.Select(d => new CurveDelta(d.Mv, d.Mhz)).ToList();
            c.DomainOffsets = DomainOffsets?.Select(d => new DomainOffset { Domain = d.Domain, Mhz = d.Mhz }).ToList();
            return c;
        }
    }

    /// <summary>One NVIDIA GPU, read and tuned through NVML. NVML is thread-safe.</summary>
    public sealed class NvmlGpu
    {
        private static readonly object InitLock = new object();
        private static int initCount;

        private readonly IntPtr handle;
        private int rawMemMin, rawMemMax;
        private double memScale = 1;
        private ulong? energyStart;

        public int Index { get; }
        public string Name { get; private set; } = "NVIDIA GPU";
        public string Uuid { get; private set; } = "";
        public string Driver { get; private set; } = "";
        public string Vbios { get; private set; } = "";
        public string Pcie { get; private set; } = "";
        public uint PciVendor { get; private set; }
        public uint PciDevice { get; private set; }
        /// <summary>As Windows writes it in SUBSYS_xxxxxxxx: (subsystem id &lt;&lt; 16) | subsystem vendor.</summary>
        public uint PciSubsys { get; private set; }
        public uint PciBus { get; private set; }

        /// <summary>Static facts shown on the GPU details card.</summary>
        public Dictionary<string, string> Details { get; } = new Dictionary<string, string>();
        public GpuLimits Limits { get; } = new GpuLimits();

        private NvmlGpu(int index, IntPtr handle)
        {
            Index = index;
            this.handle = handle;
        }

        // ---------- Library lifetime ----------

        /// <summary>Starts NVML. Returns null on success or a readable reason on failure.</summary>
        public static string? Init()
        {
            lock (InitLock)
            {
                if (initCount > 0) { initCount++; return null; }
                try
                {
                    Nvml.Prepare();
                    int r = Nvml.nvmlInit_v2();
                    if (r != Nvml.SUCCESS) return "The NVIDIA driver didn't start NVML: " + Nvml.ErrorText(r);
                    initCount = 1;
                    return null;
                }
                catch (DllNotFoundException)
                {
                    return "No NVIDIA driver found (nvml.dll is missing). Install the GeForce driver and restart GPTuner.";
                }
                catch (Exception ex)
                {
                    return "Couldn't load the NVIDIA driver library: " + ex.Message;
                }
            }
        }

        public static void Shutdown()
        {
            lock (InitLock)
            {
                if (initCount == 0) return;
                if (--initCount == 0)
                {
                    try { Nvml.nvmlShutdown(); } catch { /* unloading */ }
                }
            }
        }

        public static List<string> ListNames()
        {
            var names = new List<string>();
            uint n = 0;
            if (!Call(() => Nvml.nvmlDeviceGetCount_v2(out n), out _)) return names;
            for (uint i = 0; i < n; i++)
            {
                if (Nvml.nvmlDeviceGetHandleByIndex_v2(i, out IntPtr h) != Nvml.SUCCESS) continue;
                var buf = new byte[96];
                names.Add(Nvml.nvmlDeviceGetName(h, buf, (uint)buf.Length) == Nvml.SUCCESS ? Nvml.FromBuffer(buf) : "GPU " + i);
            }
            return names;
        }

        public static NvmlGpu? Open(int index, out string? error)
        {
            error = null;
            uint count = 0;
            if (!Call(() => Nvml.nvmlDeviceGetCount_v2(out count), out int rc))
            {
                error = "Couldn't list NVIDIA GPUs: " + Nvml.ErrorText(rc);
                return null;
            }
            if (count == 0) { error = "No NVIDIA GPU was found."; return null; }
            if (index < 0 || index >= count) index = 0;

            IntPtr h = IntPtr.Zero;
            if (!Call(() => Nvml.nvmlDeviceGetHandleByIndex_v2((uint)index, out h), out rc))
            {
                error = "Couldn't open the GPU: " + Nvml.ErrorText(rc);
                return null;
            }

            var gpu = new NvmlGpu(index, h);
            gpu.ReadIdentity();
            gpu.ReadLimits();
            return gpu;
        }

        // ---------- Identity and limits ----------

        private void ReadIdentity()
        {
            var buf = new byte[96];
            if (Call(() => Nvml.nvmlDeviceGetName(handle, buf, (uint)buf.Length), out _)) Name = Nvml.FromBuffer(buf);
            var uuid = new byte[96];
            if (Call(() => Nvml.nvmlDeviceGetUUID(handle, uuid, (uint)uuid.Length), out _)) Uuid = Nvml.FromBuffer(uuid);
            var drv = new byte[96];
            if (Call(() => Nvml.nvmlSystemGetDriverVersion(drv, (uint)drv.Length), out _)) Driver = Nvml.FromBuffer(drv);
            var bios = new byte[96];
            if (Call(() => Nvml.nvmlDeviceGetVbiosVersion(handle, bios, (uint)bios.Length), out _)) Vbios = Nvml.FromBuffer(bios);
            uint gen = 0, width = 0;
            if (Call(() => Nvml.nvmlDeviceGetCurrPcieLinkGeneration(handle, out gen), out _)
                && Call(() => Nvml.nvmlDeviceGetCurrPcieLinkWidth(handle, out width), out _))
                Pcie = $"PCIe {gen}.0 x{width}";
            Nvml.PciInfo pci = default;
            if (Call(() => Nvml.nvmlDeviceGetPciInfo_v3(handle, out pci), out _))
            {
                PciVendor = pci.PciDeviceId & 0xFFFF;
                PciDevice = pci.PciDeviceId >> 16;
                PciSubsys = pci.PciSubSystemId;
                PciBus = pci.Bus;
            }
        }

        private void ReadLimits()
        {
            var l = Limits;

            // Clock offsets: supported if the current offset can be read back through any interface.
            ProbeOffset(memory: false);
            ProbeOffset(memory: true);
            rawMemMin = l.MemMin;
            rawMemMax = l.MemMax;

            // Power limit, shown like other tuners as a percentage of the card's default limit.
            uint def = 0, pmin = 0, pmax = 0;
            if (Call(() => Nvml.nvmlDeviceGetPowerManagementDefaultLimit(handle, out def), out _)
                && Call(() => Nvml.nvmlDeviceGetPowerManagementLimitConstraints(handle, out pmin, out pmax), out _)
                && def > 0 && pmax >= pmin)
            {
                l.CanPower = true;
                l.PowerDefaultW = def / 1000.0;
                l.PowerMinW = pmin / 1000.0;
                l.PowerMaxW = pmax / 1000.0;
                l.PowerMinPct = (int)Math.Ceiling(pmin * 100.0 / def);
                l.PowerMaxPct = (int)Math.Ceiling(pmax * 100.0 / def - 1e-9); // the watts field reaches the exact maximum
                if (l.PowerMaxPct < 100) l.PowerMaxPct = 100;
                if (l.PowerMinPct > 100) l.PowerMinPct = 100;
            }

            // GPU temperature target (the driver's "acoustic" threshold).
            uint t = 0;
            if (Call(() => Nvml.nvmlDeviceGetTemperatureThreshold(handle, Nvml.TEMP_THRESHOLD_ACOUSTIC_CURR, out t), out _) && t > 0)
            {
                l.CanTemp = true;
                l.TempDefault = (int)t;
                if (Call(() => Nvml.nvmlDeviceGetTemperatureThreshold(handle, Nvml.TEMP_THRESHOLD_ACOUSTIC_MIN, out t), out _) && t > 0) l.TempMin = (int)t;
                if (Call(() => Nvml.nvmlDeviceGetTemperatureThreshold(handle, Nvml.TEMP_THRESHOLD_ACOUSTIC_MAX, out t), out _) && t > 0) l.TempMax = (int)t;
                if (l.TempMin > l.TempDefault) l.TempMin = l.TempDefault;
                if (l.TempMax < l.TempDefault) l.TempMax = l.TempDefault;
            }

            // Clock range for the curve editor.
            uint mx = 0, boost = 0;
            if (Call(() => Nvml.nvmlDeviceGetMaxClockInfo(handle, Nvml.CLOCK_GRAPHICS, out mx), out _) && mx > 0) l.ClockMax = (int)mx;
            if (Call(() => Nvml.nvmlDeviceGetMaxCustomerBoostClock(handle, Nvml.CLOCK_GRAPHICS, out boost), out _) && boost > 0) l.BoostClock = (int)boost;
            int lowest = LowestGraphicsClock();
            if (lowest > 0 && lowest < l.ClockMax) l.ClockMin = lowest;
            // Locked clocks have no getter; the entry point existing is the best check without changing anything.
            l.CanLock = HasExport("nvmlDeviceSetGpuLockedClocks") && HasExport("nvmlDeviceResetGpuLockedClocks");

            // Memory clock range for the memory lock.
            try
            {
                uint mn = 0;
                Nvml.nvmlDeviceGetSupportedMemoryClocks(handle, ref mn, null);
                if (mn > 0 && mn <= 64)
                {
                    var mem = new uint[mn];
                    if (Nvml.nvmlDeviceGetSupportedMemoryClocks(handle, ref mn, mem) == Nvml.SUCCESS && mn > 0)
                    {
                        l.MemClockMin = (int)mem.Take((int)mn).Min();
                        l.MemClockMax = (int)mem.Take((int)mn).Max();
                    }
                }
            }
            catch (EntryPointNotFoundException) { }
            l.CanMemLock = l.MemClockMax > 0 && HasExport("nvmlDeviceSetMemoryLockedClocks") && HasExport("nvmlDeviceResetMemoryLockedClocks");

            // Fans
            uint fans = 0;
            if (Call(() => Nvml.nvmlDeviceGetNumFans(handle, out fans), out _) && fans > 0)
            {
                l.FanCount = (int)fans;
                uint fmin = 0, fmax = 0;
                if (Call(() => Nvml.nvmlDeviceGetMinMaxFanSpeed(handle, out fmin, out fmax), out _) && fmax > fmin)
                {
                    l.FanMin = (int)fmin;
                    l.FanMax = (int)fmax;
                }
                // Whether setting actually works is only known on first use (it needs admin rights).
                l.CanFan = true;
            }
            ReadDetails();
        }

        private void ReadDetails()
        {
            var d = Details;
            uint a = 0, b = 0;
            if (Call(() => Nvml.nvmlDeviceGetNumGpuCores(handle, out a), out _)) d["CUDA cores"] = a.ToString("N0");
            if (Call(() => Nvml.nvmlDeviceGetMemoryBusWidth(handle, out a), out _)) d["Memory bus"] = a + "-bit";
            if (Call(() => Nvml.nvmlDeviceGetMaxPcieLinkGeneration(handle, out a), out _)
                && Call(() => Nvml.nvmlDeviceGetMaxPcieLinkWidth(handle, out b), out _)) d["PCIe (max)"] = $"Gen {a} x{b}";
            if (Limits.BoostClock > 0) d["Rated boost clock"] = Limits.BoostClock + " MHz";
            if (Limits.ClockMax > 0) d["Highest curve clock"] = Limits.ClockMax + " MHz";
            if (Call(() => Nvml.nvmlDeviceGetMaxClockInfo(handle, Nvml.CLOCK_MEM, out a), out _)) d["Memory clock (max)"] = a + " MHz";
            if (Limits.CanPower) d["Power limit range"] = $"{Limits.PowerMinW:0}–{Limits.PowerMaxW:0} W (default {Limits.PowerDefaultW:0} W)";
            if (Call(() => Nvml.nvmlDeviceGetTemperatureThreshold(handle, Nvml.TEMP_THRESHOLD_SLOWDOWN, out a), out _) && a > 0) d["Slowdown temperature"] = a + " °C";
            if (Call(() => Nvml.nvmlDeviceGetTemperatureThreshold(handle, Nvml.TEMP_THRESHOLD_SHUTDOWN, out a), out _) && a > 0) d["Shutdown temperature"] = a + " °C";
            if (Call(() => Nvml.nvmlDeviceGetTemperatureThreshold(handle, 2, out a), out _) && a > 0) d["Memory temperature limit"] = a + " °C";
            if (Limits.FanCount > 0) d["Fans"] = $"{Limits.FanCount} (manual range {Limits.FanMin}–{Limits.FanMax}%)";
            if (Vbios.Length > 0) d["VBIOS"] = Vbios;
            if (Uuid.Length > 0) d["UUID"] = Uuid;
        }

        private int LowestGraphicsClock()
        {
            try
            {
                uint n = 0;
                Nvml.nvmlDeviceGetSupportedMemoryClocks(handle, ref n, null);
                if (n == 0 || n > 64) return 0;
                var mem = new uint[n];
                if (Nvml.nvmlDeviceGetSupportedMemoryClocks(handle, ref n, mem) != Nvml.SUCCESS || n == 0) return 0;
                uint gn = 0;
                Nvml.nvmlDeviceGetSupportedGraphicsClocks(handle, mem[0], ref gn, null);
                if (gn == 0 || gn > 1024) return 0;
                var gfx = new uint[gn];
                if (Nvml.nvmlDeviceGetSupportedGraphicsClocks(handle, mem[0], ref gn, gfx) != Nvml.SUCCESS || gn == 0) return 0;
                return (int)gfx.Take((int)gn).Min();
            }
            catch (EntryPointNotFoundException) { return 0; }
            catch (DllNotFoundException) { return 0; }
        }

        private static bool HasExport(string name)
        {
            try
            {
                return System.Runtime.InteropServices.NativeLibrary.TryLoad("nvml.dll", typeof(Nvml).Assembly, null, out IntPtr lib)
                       && System.Runtime.InteropServices.NativeLibrary.TryGetExport(lib, name, out _);
            }
            catch { return false; }
        }

        /// <summary>
        /// NVML value per memory-offset step as GPTuner and MSI Afterburner show it. Found on the first
        /// non-zero memory apply by comparing with NVIDIA's own P-state offset (see MainWindow).
        /// </summary>
        public double MemScale
        {
            get => memScale;
            set
            {
                memScale = value is 0.5 or 1.0 or 2.0 ? value : 1.0;
                Limits.MemMin = (int)Math.Ceiling(rawMemMin / memScale);
                Limits.MemMax = (int)Math.Floor(rawMemMax / memScale);
            }
        }

        // ---------- Monitoring ----------

        /// <summary>Just the core temperature, for running the fan curve of a GPU that isn't on screen.</summary>
        public double? ReadTemp()
        {
            uint u = 0;
            return Call(() => Nvml.nvmlDeviceGetTemperature(handle, Nvml.TEMPERATURE_GPU, out u), out _) ? u : (double?)null;
        }

        public GpuSnapshot Read()
        {
            var s = new GpuSnapshot();
            uint u = 0;

            if (Poll(() => Nvml.nvmlDeviceGetTemperature(handle, Nvml.TEMPERATURE_GPU, out u))) s.Temp = u;

            Nvml.Utilization util = default;
            if (Poll(() => Nvml.nvmlDeviceGetUtilizationRates(handle, out util)))
            {
                s.Usage = util.Gpu;
                s.MemControllerLoad = util.Memory;
            }

            uint enc = 0, dec = 0, period = 0;
            bool hasEnc = Poll(() => Nvml.nvmlDeviceGetEncoderUtilization(handle, out enc, out period));
            bool hasDec = Poll(() => Nvml.nvmlDeviceGetDecoderUtilization(handle, out dec, out period));
            if (hasEnc || hasDec) s.VideoEngine = Math.Max(enc, dec);

            if (Poll(() => Nvml.nvmlDeviceGetClockInfo(handle, Nvml.CLOCK_GRAPHICS, out u))) s.CoreClock = u;
            if (Poll(() => Nvml.nvmlDeviceGetClockInfo(handle, Nvml.CLOCK_MEM, out u))) s.MemClock = u;
            if (Poll(() => Nvml.nvmlDeviceGetClockInfo(handle, Nvml.CLOCK_VIDEO, out u))) s.VideoClock = u;

            if (Poll(() => Nvml.nvmlDeviceGetPowerUsage(handle, out u)))
            {
                s.PowerW = Math.Round(u / 1000.0, 1);
                if (Limits.PowerDefaultW > 0) s.PowerPct = Math.Round(s.PowerW.Value * 100 / Limits.PowerDefaultW, 1);
            }
            if (Poll(() => Nvml.nvmlDeviceGetEnforcedPowerLimit(handle, out u))) s.PowerLimitW = Math.Round(u / 1000.0, 1);

            if (Limits.FanCount > 0)
            {
                double sum = 0, tsum = 0;
                int n = 0, tn = 0;
                for (uint i = 0; i < Limits.FanCount; i++)
                {
                    uint fi = i;
                    if (Poll(() => Nvml.nvmlDeviceGetFanSpeed_v2(handle, fi, out u))) { sum += u; n++; }
                    if (Poll(() => Nvml.nvmlDeviceGetTargetFanSpeed(handle, fi, out u))) { tsum += u; tn++; }
                }
                if (n > 0) s.Fan = Math.Round(sum / n);
                if (tn > 0) s.FanTarget = Math.Round(tsum / tn);

                // RPM per fan (NVML R555+). Missing on older drivers: the sampler tries NVAPI and HWiNFO next.
                if (rpmSupported != false)
                {
                    var rpms = new List<double>();
                    for (uint i = 0; i < Limits.FanCount; i++)
                    {
                        var info = new Nvml.FanSpeedInfo { Version = Nvml.FanSpeedInfoV1, Fan = i };
                        if (Poll(() => Nvml.nvmlDeviceGetFanSpeedRPM(handle, ref info)) && info.Speed < 20000) rpms.Add(info.Speed);
                    }
                    rpmSupported = rpms.Count > 0;
                    if (rpms.Count > 0)
                    {
                        s.FanRpms = rpms;
                        s.FanRpm = rpms[0];
                        s.FanRpmSource = "NVML";
                    }
                }
            }
            else if (Poll(() => Nvml.nvmlDeviceGetFanSpeed(handle, out u)))
            {
                s.Fan = u;
            }

            Nvml.Memory mem = default;
            if (Poll(() => Nvml.nvmlDeviceGetMemoryInfo(handle, out mem)))
            {
                s.VramUsedMb = Math.Round(mem.Used / 1048576.0);
                s.VramTotalMb = Math.Round(mem.Total / 1048576.0);
                if (mem.Total > 0) s.VramPct = Math.Round(mem.Used * 100.0 / mem.Total, 1);
            }
            if (hasEnc) s.Encoder = enc;
            if (hasDec) s.Decoder = dec;
            if (Poll(() => Nvml.nvmlDeviceGetPcieThroughput(handle, 1, out u))) s.PcieRxMBs = Math.Round(u / 1024.0, 1);
            if (Poll(() => Nvml.nvmlDeviceGetPcieThroughput(handle, 0, out u))) s.PcieTxMBs = Math.Round(u / 1024.0, 1);
            ulong mj = 0;
            if (Poll(() => Nvml.nvmlDeviceGetTotalEnergyConsumption(handle, out mj)))
            {
                energyStart ??= mj;
                s.EnergyWh = Math.Round((mj - energyStart.Value) / 3_600_000.0, 2);
            }

            int ps = 0;
            if (Poll(() => Nvml.nvmlDeviceGetPerformanceState(handle, out ps)) && ps >= 0 && ps < 32) s.PState = ps;

            if (Limits.CanCore && ReadOffsetRaw(false, out int off)) s.CoreOffset = off;
            if (Limits.CanMem && ReadOffsetRaw(true, out off)) s.MemOffset = (int)Math.Round(off / memScale);
            if (Limits.CanTemp && Poll(() => Nvml.nvmlDeviceGetTemperatureThreshold(handle, Nvml.TEMP_THRESHOLD_ACOUSTIC_CURR, out u))) s.TempLimit = (int)u;

            ulong reasons = 0;
            if (Poll(() => Nvml.nvmlDeviceGetCurrentClocksEventReasons(handle, out reasons))
                || Poll(() => Nvml.nvmlDeviceGetCurrentClocksThrottleReasons(handle, out reasons)))
                s.Limits = DescribeReasons(reasons);

            return s;
        }

        /// <summary>The "limit" flags tuners show: what is holding the clock down right now.</summary>
        private static List<string> DescribeReasons(ulong r)
        {
            var list = new List<string>();
            if ((r & (Nvml.REASON_SW_POWER_CAP | Nvml.REASON_HW_POWER_BRAKE)) != 0) list.Add("Power");
            if ((r & (Nvml.REASON_SW_THERMAL | Nvml.REASON_HW_THERMAL)) != 0) list.Add("Thermal");
            if ((r & Nvml.REASON_HW_SLOWDOWN) != 0) list.Add("Hardware slowdown");
            if ((r & Nvml.REASON_SYNC_BOOST) != 0) list.Add("Sync boost");
            if ((r & (Nvml.REASON_APP_CLOCKS | Nvml.REASON_DISPLAY_CLOCKS)) != 0) list.Add("Clock setting");
            if (list.Count == 0 && (r & Nvml.REASON_GPU_IDLE) != 0) list.Add("Idle");
            return list;
        }

        /// <summary>The speed the driver is driving one fan towards (%), or null.</summary>
        public int? ReadFanTarget(int fan)
        {
            uint u = 0;
            if (Call(() => Nvml.nvmlDeviceGetTargetFanSpeed(handle, (uint)fan, out u), out _)) return (int)u;
            if (Call(() => Nvml.nvmlDeviceGetFanSpeed_v2(handle, (uint)fan, out u), out _)) return (int)u;
            return null;
        }

        private bool? rpmSupported;

        // ---------- Clock offsets (three interfaces) ----------

        private enum OffsetPath { None, Vf, Offsets, External }
        private OffsetPath corePath, memPath;
        private IClockOffsetBackend? external;

        private bool TryClockOffsets(bool memory, out Nvml.ClockOffset info, out int rc)
        {
            var i = new Nvml.ClockOffset { Version = Nvml.ClockOffsetV1, Type = memory ? Nvml.CLOCK_MEM : Nvml.CLOCK_GRAPHICS, Pstate = 0 };
            bool ok = Call(() => Nvml.nvmlDeviceGetClockOffsets(handle, ref i), out rc);
            info = i;
            return ok;
        }

        private void ProbeOffset(bool memory)
        {
            var l = Limits;
            int cur = 0, min = 0, max = 0, rcVf, rcOff = 0;
            bool vf = memory
                ? Call(() => Nvml.nvmlDeviceGetMemClkVfOffset(handle, out cur), out rcVf)
                : Call(() => Nvml.nvmlDeviceGetGpcClkVfOffset(handle, out cur), out rcVf);
            OffsetPath path = OffsetPath.None;
            string? reason = null;
            if (vf)
            {
                path = OffsetPath.Vf;
                bool range = memory
                    ? Call(() => Nvml.nvmlDeviceGetMemClkMinMaxVfOffset(handle, out min, out max), out _)
                    : Call(() => Nvml.nvmlDeviceGetGpcClkMinMaxVfOffset(handle, out min, out max), out _);
                if (!range || max <= min) { min = 0; max = 0; }
            }
            else if (TryClockOffsets(memory, out var info, out rcOff))
            {
                path = OffsetPath.Offsets;
                min = info.MinClockOffsetMHz;
                max = info.MaxClockOffsetMHz;
            }
            else
            {
                reason = $"The driver didn't report a {(memory ? "memory" : "core")} clock offset "
                       + $"(NVML VF offset: {Nvml.ErrorText(rcVf)}; NVML clock offsets: {Nvml.ErrorText(rcOff)}).";
            }

            if (memory)
            {
                memPath = path; l.CanMem = path != OffsetPath.None; l.MemReason = reason;
                l.MemVia = path == OffsetPath.Vf ? "NVML" : path == OffsetPath.Offsets ? "NVML clock offsets" : "";
                if (max > min) { l.MemMin = min; l.MemMax = max; }
            }
            else
            {
                corePath = path; l.CanCore = path != OffsetPath.None; l.CoreReason = reason;
                l.CoreVia = path == OffsetPath.Vf ? "NVML" : path == OffsetPath.Offsets ? "NVML clock offsets" : "";
                if (max > min) { l.CoreMin = min; l.CoreMax = max; }
            }
        }

        /// <summary>
        /// Gives the offsets NVML couldn't reach a second route (NVAPI P-states). Only fills the gaps:
        /// a working NVML path is always kept.
        /// </summary>
        public void AttachFallback(IClockOffsetBackend backend)
        {
            external = backend;
            var l = Limits;
            if (corePath == OffsetPath.None)
            {
                if (backend.TryRead(false, out _, out int min, out int max, out string? err))
                {
                    corePath = OffsetPath.External; l.CanCore = true; l.CoreReason = null; l.CoreVia = backend.Name;
                    if (max > min) { l.CoreMin = min; l.CoreMax = max; }
                }
                else l.CoreReason += " " + backend.Name + ": " + err;
            }
            if (memPath == OffsetPath.None)
            {
                if (backend.TryRead(true, out _, out int min, out int max, out string? err))
                {
                    memPath = OffsetPath.External; l.CanMem = true; l.MemReason = null; l.MemVia = backend.Name;
                    if (max > min) { rawMemMin = min; rawMemMax = max; }
                    MemScale = memScale; // recompute the shown range
                }
                else l.MemReason += " " + backend.Name + ": " + err;
            }
        }

        /// <summary>Reads an offset in the driver's raw MHz.</summary>
        private bool ReadOffsetRaw(bool memory, out int raw)
        {
            raw = 0;
            int v = 0;
            switch (memory ? memPath : corePath)
            {
                case OffsetPath.Vf:
                    bool ok = memory
                        ? Call(() => Nvml.nvmlDeviceGetMemClkVfOffset(handle, out v), out _)
                        : Call(() => Nvml.nvmlDeviceGetGpcClkVfOffset(handle, out v), out _);
                    raw = v;
                    return ok;
                case OffsetPath.Offsets:
                    if (!TryClockOffsets(memory, out var info, out _)) return false;
                    raw = info.ClockOffsetMHz;
                    return true;
                case OffsetPath.External:
                    if (external == null || !external.TryRead(memory, out v, out _, out _, out _)) return false;
                    raw = v;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Writes an offset in the driver's raw MHz. Returns a readable error, or null.</summary>
        private string? WriteOffsetRaw(bool memory, int raw)
        {
            int rc;
            switch (memory ? memPath : corePath)
            {
                case OffsetPath.Vf:
                    bool ok = memory
                        ? Call(() => Nvml.nvmlDeviceSetMemClkVfOffset(handle, raw), out rc)
                        : Call(() => Nvml.nvmlDeviceSetGpcClkVfOffset(handle, raw), out rc);
                    return ok ? null : Explain(rc);
                case OffsetPath.Offsets:
                    var i = new Nvml.ClockOffset
                    {
                        Version = Nvml.ClockOffsetV1,
                        Type = memory ? Nvml.CLOCK_MEM : Nvml.CLOCK_GRAPHICS,
                        Pstate = 0,
                        ClockOffsetMHz = raw
                    };
                    return Call(() => Nvml.nvmlDeviceSetClockOffsets(handle, ref i), out rc) ? null : Explain(rc);
                case OffsetPath.External:
                    return external?.Write(memory, raw) ?? "no driver interface.";
                default:
                    return "not supported by this card or driver.";
            }
        }

        // ---------- Tuning ----------

        /// <summary>Applies every supported value. Returns one readable message per value that failed.</summary>
        public List<string> Apply(TuneValues v)
        {
            var errors = new List<string>();
            var l = Limits;

            if (l.CanCore)
            {
                // With a custom curve the per-point offsets carry the whole change.
                int core = v.UsesCurve ? 0 : Math.Clamp(v.CoreOffset, l.CoreMin, l.CoreMax);
                string? err = WriteOffsetRaw(false, core);
                if (err != null) errors.Add("Core clock: " + err);
            }
            if (l.CanMem)
            {
                int memOff = Math.Clamp((int)Math.Round(v.MemOffset * memScale), rawMemMin, rawMemMax);
                string? err = WriteOffsetRaw(true, memOff);
                if (err != null) errors.Add("Memory clock: " + err);
            }
            if (l.CanPower)
            {
                double watts = TargetWatts(v);
                uint mw = (uint)Math.Round(watts * 1000);
                if (!Call(() => Nvml.nvmlDeviceSetPowerManagementLimit(handle, mw), out int rc))
                    errors.Add("Power limit: " + Explain(rc));
            }
            if (l.CanLock)
            {
                int rc;
                bool ok;
                if (v.MaxClock > 0 || v.MinClock > 0)
                {
                    uint max = (uint)(v.MaxClock > 0 ? Math.Clamp(v.MaxClock, l.ClockMin, l.ClockMax) : l.ClockMax);
                    uint min = (uint)(v.MinClock > 0 ? Math.Clamp(v.MinClock, l.ClockMin, (int)max) : l.ClockMin);
                    ok = Call(() => Nvml.nvmlDeviceSetGpuLockedClocks(handle, min, max), out rc);
                }
                else
                {
                    ok = Call(() => Nvml.nvmlDeviceResetGpuLockedClocks(handle), out rc);
                }
                if (!ok) errors.Add("Clock curve: " + Explain(rc));
            }
            if (l.CanMemLock)
            {
                int rc;
                bool ok;
                if (v.MemMaxClock > 0 || v.MemMinClock > 0)
                {
                    uint max = (uint)(v.MemMaxClock > 0 ? Math.Clamp(v.MemMaxClock, l.MemClockMin, l.MemClockMax) : l.MemClockMax);
                    uint min = (uint)(v.MemMinClock > 0 ? Math.Clamp(v.MemMinClock, l.MemClockMin, (int)max) : l.MemClockMin);
                    ok = Call(() => Nvml.nvmlDeviceSetMemoryLockedClocks(handle, min, max), out rc);
                }
                else ok = Call(() => Nvml.nvmlDeviceResetMemoryLockedClocks(handle), out rc);
                if (!ok) errors.Add("Memory clock range: " + Explain(rc));
            }
            if (l.CanTemp)
            {
                int temp = Math.Clamp(v.TempLimit, l.TempMin, l.TempMax);
                if (!Call(() => Nvml.nvmlDeviceSetTemperatureThreshold(handle, Nvml.TEMP_THRESHOLD_ACOUSTIC_CURR, ref temp), out int rc))
                    errors.Add("Temperature limit: " + Explain(rc));
            }
            return errors;
        }

        /// <summary>The power limit a TuneValues asks for, in watts, inside the driver's range.</summary>
        public double TargetWatts(TuneValues v)
        {
            var l = Limits;
            double watts = v.PowerW > 0 ? v.PowerW : l.PowerDefaultW * Math.Clamp(v.PowerPct, l.PowerMinPct, l.PowerMaxPct) / 100.0;
            return Math.Clamp(watts, l.PowerMinW, l.PowerMaxW);
        }

        /// <summary>The current power limit in watts, or null.</summary>
        public double? ReadPowerLimitW()
        {
            uint mw = 0;
            return Limits.CanPower && Call(() => Nvml.nvmlDeviceGetPowerManagementLimit(handle, out mw), out _) ? mw / 1000.0 : null;
        }

        public TuneValues Defaults(int? factoryTempLimit) => new TuneValues
        {
            CoreOffset = 0,
            MemOffset = 0,
            PowerPct = 100,
            TempLimit = factoryTempLimit ?? Limits.TempDefault
        };

        /// <summary>What the driver is set to right now (offsets, power limit, temperature target).</summary>
        public TuneValues ReadCurrent(int? factoryTempLimit)
        {
            var v = Defaults(factoryTempLimit);
            if (Limits.CanCore && ReadOffsetRaw(false, out int off)) v.CoreOffset = off;
            if (Limits.CanMem && ReadOffsetRaw(true, out off)) v.MemOffset = (int)Math.Round(off / memScale);
            uint mw = 0;
            if (Limits.CanPower && Limits.PowerDefaultW > 0
                && Call(() => Nvml.nvmlDeviceGetPowerManagementLimit(handle, out mw), out _))
            {
                v.PowerPct = (int)Math.Round(mw / 10.0 / Limits.PowerDefaultW);
                v.PowerW = (int)Math.Round(mw / 1000.0);
            }
            uint t = 0;
            if (Limits.CanTemp && Call(() => Nvml.nvmlDeviceGetTemperatureThreshold(handle, Nvml.TEMP_THRESHOLD_ACOUSTIC_CURR, out t), out _) && t > 0)
                v.TempLimit = (int)t;
            return v;
        }

        /// <summary>
        /// Holds the core at one clock (boost lock / clock lock), or with null puts back the clock range
        /// of <paramref name="restore"/>. Returns null or an error.
        /// </summary>
        public string? SetClockLock(int? mhz, TuneValues restore)
        {
            if (!Limits.CanLock) return "Clock locking isn't available on this card or driver.";
            int rc;
            bool ok;
            if (mhz is int f)
            {
                uint c = (uint)Math.Clamp(f, Limits.ClockMin, Limits.ClockMax);
                ok = Call(() => Nvml.nvmlDeviceSetGpuLockedClocks(handle, c, c), out rc);
            }
            else if (restore.MaxClock > 0 || restore.MinClock > 0)
            {
                uint max = (uint)(restore.MaxClock > 0 ? Math.Clamp(restore.MaxClock, Limits.ClockMin, Limits.ClockMax) : Limits.ClockMax);
                uint min = (uint)(restore.MinClock > 0 ? Math.Clamp(restore.MinClock, Limits.ClockMin, (int)max) : Limits.ClockMin);
                ok = Call(() => Nvml.nvmlDeviceSetGpuLockedClocks(handle, min, max), out rc);
            }
            else ok = Call(() => Nvml.nvmlDeviceResetGpuLockedClocks(handle), out rc);
            return ok ? null : Explain(rc);
        }

        /// <summary>Sets one fan (or every fan when <paramref name="fan"/> is null) to a fixed duty.</summary>
        public string? SetFan(int percent, int? fan = null)
        {
            if (!Limits.CanFan) return "Fan control isn't available on this card or driver.";
            uint p = (uint)Math.Clamp(percent, Limits.FanMin, Limits.FanMax);
            for (uint i = 0; i < Limits.FanCount; i++)
            {
                if (fan.HasValue && fan.Value != i) continue;
                uint fi = i;
                if (!Call(() => Nvml.nvmlDeviceSetFanSpeed_v2(handle, fi, p), out int rc))
                    return "Fan: " + Explain(rc);
            }
            return null;
        }

        /// <summary>Hands one fan (or every fan) back to the card's own automatic curve (including 0 RPM mode).</summary>
        public string? SetFanAuto(int? fan = null)
        {
            if (Limits.FanCount == 0) return null;
            for (uint i = 0; i < Limits.FanCount; i++)
            {
                if (fan.HasValue && fan.Value != i) continue;
                uint fi = i;
                if (!Call(() => Nvml.nvmlDeviceSetDefaultFanSpeed_v2(handle, fi), out int rc))
                    return "Fan: " + Explain(rc);
            }
            return null;
        }

        private static string Explain(int rc) => rc switch
        {
            Nvml.ERROR_NO_PERMISSION => "Windows refused the change. Run GPTuner as administrator.",
            Nvml.ERROR_NOT_SUPPORTED => "not supported by this card or driver.",
            _ => Nvml.ErrorText(rc)
        };

        /// <summary>Runs an NVML call. Missing entry points (older drivers) count as "not supported".</summary>
        // Readings whose NVML function this driver doesn't have, by call site. Each missing function used to
        // throw (and catch) an exception on every reading; now it's tried once.
        private readonly HashSet<int> missingReads = new HashSet<int>();

        /// <summary>A read-only NVML call made on every reading (see missingReads).</summary>
        private bool Poll(Func<int> f, [System.Runtime.CompilerServices.CallerLineNumber] int site = 0)
        {
            // The curve diagnostic reads from a worker thread while the sampler reads too.
            lock (missingReads) if (missingReads.Contains(site)) return false;
            try { return f() == Nvml.SUCCESS; }
            catch (EntryPointNotFoundException) { lock (missingReads) missingReads.Add(site); return false; }
            catch (DllNotFoundException) { lock (missingReads) missingReads.Add(site); return false; }
        }

        private static bool Call(Func<int> f, out int code)
        {
            try { code = f(); }
            catch (EntryPointNotFoundException) { code = Nvml.ERROR_NOT_SUPPORTED; }
            catch (DllNotFoundException) { code = Nvml.ERROR_NOT_SUPPORTED; }
            return code == Nvml.SUCCESS;
        }
    }
}
