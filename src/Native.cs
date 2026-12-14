using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace VramPulse
{
    public class AdapterDesc
    {
        public string Name;
        public string Luid;      // 跟效能計數器的實例名稱同格式：0x00000000_0x0000D3A5
        public uint VendorId;
        public ulong DedicatedTotal;
        public ulong SharedTotal;
    }

    /// <summary>用 DXGI 列出顯示卡（任何廠牌都適用），拿到名稱、LUID、專用記憶體總量。</summary>
    public static class Dxgi
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
            public uint Flags;
        }

        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIFactory1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1 adapter);
            void IsCurrent();
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDXGIAdapter1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
        }

        [DllImport("dxgi.dll")]
        static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

        public static List<AdapterDesc> Enumerate()
        {
            var list = new List<AdapterDesc>();
            try
            {
                Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                IDXGIFactory1 factory;
                if (CreateDXGIFactory1(ref iid, out factory) < 0 || factory == null) return list;
                for (uint i = 0; i < 16; i++)
                {
                    IDXGIAdapter1 ad;
                    if (factory.EnumAdapters1(i, out ad) != 0 || ad == null) break;
                    DXGI_ADAPTER_DESC1 d;
                    if (ad.GetDesc1(out d) == 0)
                    {
                        bool software = (d.Flags & 2) != 0 || d.VendorId == 0x1414;
                        if (!software)
                        {
                            var a = new AdapterDesc();
                            a.Name = d.Description;
                            a.VendorId = d.VendorId;
                            a.DedicatedTotal = d.DedicatedVideoMemory.ToUInt64();
                            a.SharedTotal = d.SharedSystemMemory.ToUInt64();
                            a.Luid = string.Format("0x{0:X8}_0x{1:X8}", d.LuidHigh, d.LuidLow);
                            list.Add(a);
                        }
                    }
                    Marshal.ReleaseComObject(ad);
                }
                Marshal.ReleaseComObject(factory);
            }
            catch { }
            return list;
        }
    }

    public class NvmlDevice
    {
        public IntPtr Handle;
        public string Name;
        public ulong Total, Used;
        public int Util = -1, Temp = -1, Fan = -1;
        public double PowerW = -1, PowerLimitW = -1;
        public bool Taken;
    }

    /// <summary>NVIDIA 管理函式庫（跟 nvidia-smi 同一個資料來源）。</summary>
    public class Nvml
    {
        [StructLayout(LayoutKind.Sequential)] struct Mem { public ulong total, free, used; }
        [StructLayout(LayoutKind.Sequential)] struct MemV2 { public uint version; public ulong total, reserved, free, used; }
        [StructLayout(LayoutKind.Sequential)] struct Utilz { public uint gpu, memory; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string path);
        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] static extern int nvmlInit();
        [DllImport("nvml.dll")] static extern int nvmlShutdown();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")] static extern int nvmlDeviceGetCount(out uint count);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] static extern int nvmlDeviceGetHandleByIndex(uint index, out IntPtr dev);
        [DllImport("nvml.dll", CharSet = CharSet.Ansi)] static extern int nvmlDeviceGetName(IntPtr dev, StringBuilder name, uint length);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr dev, out Mem mem);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo_v2(IntPtr dev, ref MemV2 mem);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out Utilz u);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint temp);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint milliwatts);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr dev, out uint milliwatts);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetFanSpeed(IntPtr dev, out uint percent);

        public readonly List<NvmlDevice> Devices = new List<NvmlDevice>();
        public bool Ok;
        bool useV2 = true;

        public Nvml()
        {
            try
            {
                // 新版驅動把 nvml.dll 放在 System32；舊版放在 NVSMI 資料夾。
                if (LoadLibrary("nvml.dll") == IntPtr.Zero)
                {
                    string alt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvml.dll");
                    if (!File.Exists(alt) || LoadLibrary(alt) == IntPtr.Zero) return;
                }
                if (nvmlInit() != 0) return;
                uint n;
                if (nvmlDeviceGetCount(out n) != 0) return;
                for (uint i = 0; i < n; i++)
                {
                    IntPtr h;
                    if (nvmlDeviceGetHandleByIndex(i, out h) != 0) continue;
                    var d = new NvmlDevice();
                    d.Handle = h;
                    var sb = new StringBuilder(128);
                    d.Name = nvmlDeviceGetName(h, sb, 128) == 0 ? sb.ToString() : "NVIDIA GPU " + i;
                    Devices.Add(d);
                }
                Ok = Devices.Count > 0;
            }
            catch { Ok = false; }
        }

        public void Refresh()
        {
            if (!Ok) return;
            foreach (NvmlDevice d in Devices)
            {
                try
                {
                    bool got = false;
                    if (useV2)
                    {
                        var m2 = new MemV2();
                        m2.version = (uint)(Marshal.SizeOf(typeof(MemV2)) | (2 << 24));
                        try
                        {
                            if (nvmlDeviceGetMemoryInfo_v2(d.Handle, ref m2) == 0) { d.Total = m2.total; d.Used = m2.used; got = true; }
                            else useV2 = false;
                        }
                        catch (EntryPointNotFoundException) { useV2 = false; }
                    }
                    if (!got)
                    {
                        Mem m;
                        if (nvmlDeviceGetMemoryInfo(d.Handle, out m) == 0) { d.Total = m.total; d.Used = m.used; }
                    }
                    Utilz u; uint v;
                    d.Util = nvmlDeviceGetUtilizationRates(d.Handle, out u) == 0 ? (int)u.gpu : -1;
                    d.Temp = nvmlDeviceGetTemperature(d.Handle, 0, out v) == 0 ? (int)v : -1;
                    d.PowerW = nvmlDeviceGetPowerUsage(d.Handle, out v) == 0 ? v / 1000.0 : -1;
                    d.PowerLimitW = nvmlDeviceGetEnforcedPowerLimit(d.Handle, out v) == 0 ? v / 1000.0 : -1;
                    d.Fan = nvmlDeviceGetFanSpeed(d.Handle, out v) == 0 ? (int)v : -1;
                }
                catch { }
            }
        }

        public void Shutdown()
        {
            try { if (Ok) nvmlShutdown(); } catch { }
        }
    }
}
