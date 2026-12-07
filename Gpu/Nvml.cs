using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace GpuClocksmith.Gpu
{
    /// <summary>
    /// Thin P/Invoke layer over NVIDIA's NVML library (nvml.dll), which every GeForce driver installs
    /// into System32. Only documented, public NVML functions are used. Newer functions that an older
    /// driver lacks throw EntryPointNotFoundException; <see cref="NvmlGpu"/> catches that and marks the
    /// feature as unsupported instead of failing.
    /// </summary>
    internal static class Nvml
    {
        private const string Lib = "nvml.dll";

        public const int SUCCESS = 0;
        public const int ERROR_NOT_SUPPORTED = 3;
        public const int ERROR_NO_PERMISSION = 4;
        public const int ERROR_INSUFFICIENT_SIZE = 7;

        // nvmlTemperatureSensors_t
        public const int TEMPERATURE_GPU = 0;

        // nvmlTemperatureThresholds_t
        public const int TEMP_THRESHOLD_SHUTDOWN = 0;
        public const int TEMP_THRESHOLD_SLOWDOWN = 1;
        public const int TEMP_THRESHOLD_GPU_MAX = 3;
        public const int TEMP_THRESHOLD_ACOUSTIC_MIN = 4;
        public const int TEMP_THRESHOLD_ACOUSTIC_CURR = 5;
        public const int TEMP_THRESHOLD_ACOUSTIC_MAX = 6;

        // nvmlClockType_t
        public const int CLOCK_GRAPHICS = 0;
        public const int CLOCK_SM = 1;
        public const int CLOCK_MEM = 2;
        public const int CLOCK_VIDEO = 3;

        // Clock event (throttle) reasons
        public const ulong REASON_GPU_IDLE = 0x1;
        public const ulong REASON_APP_CLOCKS = 0x2;
        public const ulong REASON_SW_POWER_CAP = 0x4;
        public const ulong REASON_HW_SLOWDOWN = 0x8;
        public const ulong REASON_SYNC_BOOST = 0x10;
        public const ulong REASON_SW_THERMAL = 0x20;
        public const ulong REASON_HW_THERMAL = 0x40;
        public const ulong REASON_HW_POWER_BRAKE = 0x80;
        public const ulong REASON_DISPLAY_CLOCKS = 0x100;

        [StructLayout(LayoutKind.Sequential)]
        public struct Utilization
        {
            public uint Gpu;
            public uint Memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Memory
        {
            public ulong Total;
            public ulong Free;
            public ulong Used;
        }

        /// <summary>nvmlPciInfo_t (v3 layout).</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct PciInfo
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] BusIdLegacy;
            public uint Domain;
            public uint Bus;
            public uint Device;
            public uint PciDeviceId;     // (device id << 16) | vendor id
            public uint PciSubSystemId;  // (subsystem id << 16) | subsystem vendor id
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] BusId;
        }

        static Nvml()
        {
            try { NativeLibrary.SetDllImportResolver(typeof(Nvml).Assembly, Resolve); }
            catch (InvalidOperationException) { /* a resolver is already registered */ }
        }

        /// <summary>Runs the static constructor, so the library resolver is in place before the first call.</summary>
        public static void Prepare() { }

        private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
        {
            if (!name.Equals(Lib, StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
            string[] candidates =
            {
                Path.Combine(Environment.SystemDirectory, Lib),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                             "NVIDIA Corporation", "NVSMI", Lib)
            };
            foreach (var c in candidates)
                if (File.Exists(c) && NativeLibrary.TryLoad(c, out IntPtr h)) return h;
            return NativeLibrary.TryLoad(Lib, assembly, path, out IntPtr fallback) ? fallback : IntPtr.Zero;
        }

        public static string ErrorText(int code)
        {
            try
            {
                IntPtr p = nvmlErrorString(code);
                if (p != IntPtr.Zero) return Marshal.PtrToStringAnsi(p) ?? ("NVML error " + code);
            }
            catch { /* library missing */ }
            return "NVML error " + code;
        }

        public static string FromBuffer(byte[] buffer)
        {
            int n = Array.IndexOf(buffer, (byte)0);
            return Encoding.UTF8.GetString(buffer, 0, n < 0 ? buffer.Length : n).Trim();
        }

        [DllImport(Lib)] public static extern int nvmlInit_v2();
        [DllImport(Lib)] public static extern int nvmlShutdown();
        [DllImport(Lib)] public static extern IntPtr nvmlErrorString(int result);
        [DllImport(Lib)] public static extern int nvmlSystemGetDriverVersion(byte[] version, uint length);

        [DllImport(Lib)] public static extern int nvmlDeviceGetCount_v2(out uint count);
        [DllImport(Lib)] public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport(Lib)] public static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
        [DllImport(Lib)] public static extern int nvmlDeviceGetUUID(IntPtr device, byte[] uuid, uint length);
        [DllImport(Lib)] public static extern int nvmlDeviceGetVbiosVersion(IntPtr device, byte[] version, uint length);
        [DllImport(Lib)] public static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen);
        [DllImport(Lib)] public static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr device, out uint width);

        [DllImport(Lib)] public static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
        [DllImport(Lib)] public static extern int nvmlDeviceGetTemperatureThreshold(IntPtr device, int type, out uint temp);
        [DllImport(Lib)] public static extern int nvmlDeviceSetTemperatureThreshold(IntPtr device, int type, ref int temp);

        [DllImport(Lib)] public static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization util);
        [DllImport(Lib)] public static extern int nvmlDeviceGetEncoderUtilization(IntPtr device, out uint util, out uint periodUs);
        [DllImport(Lib)] public static extern int nvmlDeviceGetDecoderUtilization(IntPtr device, out uint util, out uint periodUs);
        [DllImport(Lib)] public static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory memory);
        [DllImport(Lib)] public static extern int nvmlDeviceGetPerformanceState(IntPtr device, out int pstate);

        [DllImport(Lib)] public static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
        [DllImport(Lib)] public static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, int type, out uint mhz);
        [DllImport(Lib)] public static extern int nvmlDeviceGetCurrentClocksEventReasons(IntPtr device, out ulong reasons);
        [DllImport(Lib)] public static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);

        [DllImport(Lib)] public static extern int nvmlDeviceGetGpcClkVfOffset(IntPtr device, out int offset);
        [DllImport(Lib)] public static extern int nvmlDeviceSetGpcClkVfOffset(IntPtr device, int offset);
        [DllImport(Lib)] public static extern int nvmlDeviceGetMemClkVfOffset(IntPtr device, out int offset);
        [DllImport(Lib)] public static extern int nvmlDeviceSetMemClkVfOffset(IntPtr device, int offset);
        [DllImport(Lib)] public static extern int nvmlDeviceGetGpcClkMinMaxVfOffset(IntPtr device, out int min, out int max);
        [DllImport(Lib)] public static extern int nvmlDeviceGetMemClkMinMaxVfOffset(IntPtr device, out int min, out int max);

        /// <summary>nvmlClockOffset_v1_t (NVML R555+): the replacement for the Gpc/MemClkVfOffset calls.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct ClockOffset
        {
            public uint Version;
            public int Type;          // nvmlClockType_t: 0 graphics, 2 memory
            public int Pstate;        // nvmlPstates_t: 0 = P0
            public int ClockOffsetMHz;
            public int MinClockOffsetMHz;
            public int MaxClockOffsetMHz;
        }
        /// <summary>NVML_STRUCT_VERSION(ClockOffset, 1) = sizeof | 1 &lt;&lt; 24.</summary>
        public const uint ClockOffsetV1 = 24u | (1u << 24);
        [DllImport(Lib)] public static extern int nvmlDeviceGetClockOffsets(IntPtr device, ref ClockOffset info);
        [DllImport(Lib)] public static extern int nvmlDeviceSetClockOffsets(IntPtr device, ref ClockOffset info);

        /// <summary>nvmlFanSpeedInfo_t (NVML R555+): fan speed in RPM, per fan.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct FanSpeedInfo
        {
            public uint Version;
            public uint Fan;
            public uint Speed;
        }
        public const uint FanSpeedInfoV1 = 12u | (1u << 24);
        [DllImport(Lib)] public static extern int nvmlDeviceGetFanSpeedRPM(IntPtr device, ref FanSpeedInfo info);

        [DllImport(Lib)] public static extern int nvmlDeviceGetPciInfo_v3(IntPtr device, out PciInfo pci);
        [DllImport(Lib)] public static extern int nvmlDeviceGetMaxCustomerBoostClock(IntPtr device, int type, out uint mhz);
        [DllImport(Lib)] public static extern int nvmlDeviceGetSupportedMemoryClocks(IntPtr device, ref uint count, [Out] uint[]? clocks);
        [DllImport(Lib)] public static extern int nvmlDeviceGetSupportedGraphicsClocks(IntPtr device, uint memMhz, ref uint count, [Out] uint[]? clocks);
        [DllImport(Lib)] public static extern int nvmlDeviceSetGpuLockedClocks(IntPtr device, uint minMhz, uint maxMhz);
        [DllImport(Lib)] public static extern int nvmlDeviceResetGpuLockedClocks(IntPtr device);

        [DllImport(Lib)] public static extern int nvmlDeviceSetMemoryLockedClocks(IntPtr device, uint minMhz, uint maxMhz);
        [DllImport(Lib)] public static extern int nvmlDeviceResetMemoryLockedClocks(IntPtr device);
        [DllImport(Lib)] public static extern int nvmlDeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen);
        [DllImport(Lib)] public static extern int nvmlDeviceGetMaxPcieLinkWidth(IntPtr device, out uint width);
        [DllImport(Lib)] public static extern int nvmlDeviceGetMemoryBusWidth(IntPtr device, out uint bits);
        [DllImport(Lib)] public static extern int nvmlDeviceGetNumGpuCores(IntPtr device, out uint cores);
        [DllImport(Lib)] public static extern int nvmlDeviceGetPcieThroughput(IntPtr device, int counter, out uint kbPerSec);
        [DllImport(Lib)] public static extern int nvmlDeviceGetTotalEnergyConsumption(IntPtr device, out ulong millijoules);

        [DllImport(Lib)] public static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport(Lib)] public static extern int nvmlDeviceGetPowerManagementLimit(IntPtr device, out uint milliwatts);
        [DllImport(Lib)] public static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr device, out uint milliwatts);
        [DllImport(Lib)] public static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr device, out uint min, out uint max);
        [DllImport(Lib)] public static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
        [DllImport(Lib)] public static extern int nvmlDeviceSetPowerManagementLimit(IntPtr device, uint milliwatts);

        [DllImport(Lib)] public static extern int nvmlDeviceGetNumFans(IntPtr device, out uint count);
        [DllImport(Lib)] public static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
        [DllImport(Lib)] public static extern int nvmlDeviceGetFanSpeed_v2(IntPtr device, uint fan, out uint percent);
        [DllImport(Lib)] public static extern int nvmlDeviceGetTargetFanSpeed(IntPtr device, uint fan, out uint percent);
        [DllImport(Lib)] public static extern int nvmlDeviceGetMinMaxFanSpeed(IntPtr device, out uint min, out uint max);
        [DllImport(Lib)] public static extern int nvmlDeviceSetFanSpeed_v2(IntPtr device, uint fan, uint percent);
        [DllImport(Lib)] public static extern int nvmlDeviceSetDefaultFanSpeed_v2(IntPtr device, uint fan);
    }
}
