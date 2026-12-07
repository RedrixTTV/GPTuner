using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GpuClocksmith.Gpu
{
    /// <summary>
    /// Access to NVIDIA's driver interface (nvapi64.dll, installed with every driver).
    ///
    /// nvapi64.dll exports one function, nvapi_QueryInterface, which returns the driver function for a
    /// 32-bit ID. The voltage/frequency curve functions are not in NVIDIA's public SDK; their IDs and
    /// structure layouts used here are the ones published by the open-source nvapi-rs project
    /// (github.com/arcnmx/nvapi-rs, MIT licence). They were worked out on older GPU generations, so
    /// writes are only ever done by <see cref="VfCurve"/>, which first confirms the layout on this card
    /// with a self-test, always writes back a structure the driver itself returned (changing only the
    /// fields it means to), and reads every write back to check it.
    /// </summary>
    public sealed class NvApi : IDisposable
    {
        // Public, documented functions
        private const uint ID_Initialize = 0x0150E828;
        private const uint ID_Unload = 0xD22BDD7E;
        private const uint ID_GetErrorMessage = 0x6C2D048C;
        private const uint ID_SYS_GetDriverAndBranchVersion = 0x2926AAAD;
        private const uint ID_EnumPhysicalGPUs = 0xE5AC921F;
        private const uint ID_GPU_GetFullName = 0xCEEE8E9F;
        private const uint ID_GPU_GetBusId = 0x1BE0B8E5;
        private const uint ID_GPU_GetPCIIdentifiers = 0x2DDFB66E;

        // Undocumented READ functions (IDs as published by nvapi-rs)
        public const uint ID_GPU_GetClockBoostMask = 0x507B4B59;
        public const uint ID_GPU_GetVFPCurve = 0x21537AD4;
        public const uint ID_GPU_GetClockBoostTable = 0x23F1B133;
        public const uint ID_GPU_GetClockBoostRanges = 0x64B43A6A;
        public const uint ID_GPU_GetClockBoostLock = 0xE440B867;
        public const uint ID_GPU_GetCurrentVoltage = 0x465F9BCF;
        public const uint ID_GPU_GetCoreVoltageBoostPercent = 0x9DF23CA1;

        public const uint ID_GPU_GetPstates20 = 0x6FF81213;   // public SDK function
        public const uint ID_GPU_GetTachReading = 0x5F608315; // public SDK function

        // Undocumented WRITE functions: only called through WriteStruct, only by VfCurve.
        public const uint ID_GPU_SetClockBoostTable = 0x0733E009;
        public const uint ID_GPU_SetClockBoostLock = 0x39442CFB;
        public const uint ID_GPU_SetCoreVoltageBoostPercent = 0xB9306D9B;
        public const uint ID_GPU_SetPstates20 = 0x0F4DAE6B;   // offsets fallback (P0 graphics/memory delta)

        public const int NVAPI_OK = 0;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr QueryInterfaceFn(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NoArgsFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ErrorMessageFn(int status, [Out] byte[] text);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DriverVersionFn(out uint version, [Out] byte[] branch);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EnumGpusFn([Out] IntPtr[] handles, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GpuStringFn(IntPtr gpu, [Out] byte[] text);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GpuU32Fn(IntPtr gpu, out uint value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int PciIdsFn(IntPtr gpu, out uint deviceId, out uint subSystemId, out uint revisionId, out uint extDeviceId);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GpuStructFn(IntPtr gpu, IntPtr data);

        private IntPtr lib;
        private QueryInterfaceFn? query;
        private bool initialized;

        public string? Error { get; private set; }

        public static NvApi Open()
        {
            var api = new NvApi();
            try
            {
                if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "nvapi64.dll"), out api.lib)
                    && !NativeLibrary.TryLoad("nvapi64.dll", out api.lib))
                {
                    api.Error = "nvapi64.dll wasn't found. Is the NVIDIA driver installed?";
                    return api;
                }
                if (!NativeLibrary.TryGetExport(api.lib, "nvapi_QueryInterface", out IntPtr qi))
                {
                    api.Error = "nvapi64.dll has no nvapi_QueryInterface export.";
                    return api;
                }
                api.query = Marshal.GetDelegateForFunctionPointer<QueryInterfaceFn>(qi);
                var init = api.Get<NoArgsFn>(ID_Initialize);
                if (init == null) { api.Error = "NvAPI_Initialize isn't available."; return api; }
                int rc = init();
                if (rc != NVAPI_OK) { api.Error = "NvAPI_Initialize failed: " + api.Describe(rc); return api; }
                api.initialized = true;
            }
            catch (Exception ex)
            {
                api.Error = "Couldn't load NVAPI: " + ex.Message;
            }
            return api;
        }

        public bool Ready => initialized && Error == null;

        private T? Get<T>(uint id) where T : Delegate
        {
            if (query == null) return null;
            IntPtr p;
            try { p = query(id); }
            catch { return null; }
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
        }

        public bool Has(uint id)
        {
            if (query == null) return false;
            try { return query(id) != IntPtr.Zero; }
            catch { return false; }
        }

        public string Describe(int status)
        {
            string text = status switch
            {
                0 => "OK",
                -1 => "NVAPI_ERROR",
                -3 => "NVAPI_NO_IMPLEMENTATION",
                -5 => "NVAPI_INVALID_ARGUMENT",
                -6 => "NVAPI_NVIDIA_DEVICE_NOT_FOUND",
                -8 => "NVAPI_EXPECTED_PHYSICAL_GPU_HANDLE",
                -9 => "NVAPI_INCOMPATIBLE_STRUCT_VERSION",
                -10 => "NVAPI_HANDLE_INVALIDATED",
                -104 => "NVAPI_NOT_SUPPORTED",
                _ => "status " + status
            };
            try
            {
                var fn = Get<ErrorMessageFn>(ID_GetErrorMessage);
                if (fn != null)
                {
                    var buf = new byte[64];
                    if (fn(status, buf) == NVAPI_OK)
                    {
                        string msg = Ascii(buf);
                        if (msg.Length > 0) text += " (" + msg + ")";
                    }
                }
            }
            catch { /* message lookup is optional */ }
            return $"{status}: {text}";
        }

        public string DriverVersion()
        {
            var fn = Get<DriverVersionFn>(ID_SYS_GetDriverAndBranchVersion);
            if (fn == null) return "unknown";
            var branch = new byte[64];
            int rc = fn(out uint v, branch);
            return rc == NVAPI_OK ? $"{v / 100}.{v % 100:00} ({Ascii(branch)})" : Describe(rc);
        }

        public sealed class PhysicalGpu
        {
            public IntPtr Handle { get; set; }
            public string Name { get; set; } = "";
            public uint DeviceId { get; set; }      // (device << 16) | vendor
            public uint SubSystemId { get; set; }
            public uint BusId { get; set; }
        }

        public List<PhysicalGpu> EnumGpus(out string? error)
        {
            error = null;
            var list = new List<PhysicalGpu>();
            var fn = Get<EnumGpusFn>(ID_EnumPhysicalGPUs);
            if (fn == null) { error = "NvAPI_EnumPhysicalGPUs isn't available."; return list; }
            var handles = new IntPtr[64];
            int rc = fn(handles, out int count);
            if (rc != NVAPI_OK) { error = "NvAPI_EnumPhysicalGPUs: " + Describe(rc); return list; }
            var nameFn = Get<GpuStringFn>(ID_GPU_GetFullName);
            var pciFn = Get<PciIdsFn>(ID_GPU_GetPCIIdentifiers);
            var busFn = Get<GpuU32Fn>(ID_GPU_GetBusId);
            for (int i = 0; i < Math.Min(count, 64); i++)
            {
                var g = new PhysicalGpu { Handle = handles[i] };
                var name = new byte[64];
                if (nameFn != null && nameFn(g.Handle, name) == NVAPI_OK) g.Name = Ascii(name);
                if (pciFn != null && pciFn(g.Handle, out uint dev, out uint sub, out _, out _) == NVAPI_OK)
                {
                    g.DeviceId = dev;
                    g.SubSystemId = sub;
                }
                if (busFn != null && busFn(g.Handle, out uint bus) == NVAPI_OK) g.BusId = bus;
                list.Add(g);
            }
            return list;
        }

        /// <summary>
        /// Calls a Get… function that fills a versioned structure. The structure is zeroed, its first
        /// 4 bytes are the version word (size | version &lt;&lt; 16), and <paramref name="prefill"/> is
        /// copied in at byte 4 (the point mask the curve functions expect).
        /// </summary>
        public int ReadStruct(uint id, IntPtr gpu, int size, int version, byte[]? prefill, out byte[] data)
        {
            data = Array.Empty<byte>();
            if (id != ID_GPU_GetClockBoostMask && id != ID_GPU_GetVFPCurve && id != ID_GPU_GetClockBoostTable
                && id != ID_GPU_GetClockBoostRanges && id != ID_GPU_GetClockBoostLock
                && id != ID_GPU_GetCurrentVoltage && id != ID_GPU_GetCoreVoltageBoostPercent
                && id != ID_GPU_GetPstates20)
                throw new InvalidOperationException("ReadStruct is for Get functions only.");

            var fn = Get<GpuStructFn>(id);
            if (fn == null) return -3;

            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                var zero = new byte[size];
                BitConverter.GetBytes((uint)size | ((uint)version << 16)).CopyTo(zero, 0);
                if (prefill != null) Array.Copy(prefill, 0, zero, 4, Math.Min(prefill.Length, size - 4));
                Marshal.Copy(zero, 0, p, size);
                int rc = fn(gpu, p);
                data = new byte[size];
                Marshal.Copy(p, data, 0, size);
                return rc;
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        /// <summary>
        /// Sends a structure to a Set… function. <paramref name="data"/> must be a buffer the matching
        /// Get… function returned, with only the intended fields changed.
        /// </summary>
        public int WriteStruct(uint id, IntPtr gpu, byte[] data)
        {
            if (id != ID_GPU_SetClockBoostTable && id != ID_GPU_SetClockBoostLock && id != ID_GPU_SetCoreVoltageBoostPercent
                && id != ID_GPU_SetPstates20)
                throw new InvalidOperationException("Not an allowed write function.");
            var fn = Get<GpuStructFn>(id);
            if (fn == null) return -3;
            IntPtr p = Marshal.AllocHGlobal(data.Length);
            try
            {
                Marshal.Copy(data, 0, p, data.Length);
                return fn(gpu, p);
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        public uint? FanRpm(IntPtr gpu)
        {
            var fn = Get<GpuU32Fn>(ID_GPU_GetTachReading);
            if (fn == null) return null;
            try { return fn(gpu, out uint rpm) == NVAPI_OK && rpm < 20000 ? rpm : (uint?)null; }
            catch { return null; }
        }

        private static string Ascii(byte[] b)
        {
            int n = Array.IndexOf(b, (byte)0);
            return Encoding.ASCII.GetString(b, 0, n < 0 ? b.Length : n).Trim();
        }

        public void Dispose()
        {
            if (initialized)
            {
                try { Get<NoArgsFn>(ID_Unload)?.Invoke(); } catch { /* unloading */ }
                initialized = false;
            }
            // nvapi64.dll stays loaded: freeing it while the driver may still reference it is not worth the risk.
        }
    }
}
