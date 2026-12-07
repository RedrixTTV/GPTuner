using System;
using System.Runtime.InteropServices;

namespace GpuClocksmith.Monitoring
{
    /// <summary>CPU load and RAM use from plain Windows APIs (no driver needed).</summary>
    internal sealed class SystemStats
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME { public uint Low; public uint High; public ulong Value => ((ulong)High << 32) | Low; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

        private ulong lastIdle, lastKernel, lastUser;
        private bool primed;

        /// <summary>CPU load in percent since the previous call (null on the first call).</summary>
        public double? CpuUsage()
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
            ulong i = idle.Value, k = kernel.Value, u = user.Value;
            double? result = null;
            if (primed)
            {
                ulong di = i - lastIdle, dk = k - lastKernel, du = u - lastUser;
                ulong total = dk + du; // kernel time includes idle time
                if (total > 0) result = Math.Round(Math.Clamp((total - di) * 100.0 / total, 0, 100), 1);
            }
            lastIdle = i; lastKernel = k; lastUser = u; primed = true;
            return result;
        }

        public (double usedMb, double totalMb)? Memory()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref m)) return null;
            double total = m.ullTotalPhys / 1048576.0;
            double used = (m.ullTotalPhys - m.ullAvailPhys) / 1048576.0;
            return (Math.Round(used), Math.Round(total));
        }
    }
}
