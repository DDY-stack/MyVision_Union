using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OnnxLibary
{
    /// <summary>
    /// 与 ORT DirectML 相同的 DXGI EnumAdapters1 顺序。DeviceId 即 AppendExecutionProvider_DML 的参数。
    /// </summary>
    public static class DmlAdapters
    {
        const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;
        const uint VendorMicrosoft = 0x1414;
        const uint DeviceWarp = 0x8C;

        public readonly struct Adapter
        {
            public Adapter(int deviceId, string name)
            {
                DeviceId = deviceId;
                Name = name;
            }

            public int DeviceId { get; }
            public string Name { get; }
        }

        public static List<Adapter> ListHardware()
        {
            var result = new List<Adapter>();
            var iidFactory = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(iidFactory, out IntPtr factory) < 0 || factory == IntPtr.Zero)
                return result;

            try
            {
                var factoryVtbl = Marshal.ReadIntPtr(factory);
                var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                    Marshal.ReadIntPtr(factoryVtbl, 12 * IntPtr.Size));

                for (uint i = 0; i < 16; i++)
                {
                    if (enumAdapters1(factory, i, out IntPtr adapter) < 0 || adapter == IntPtr.Zero)
                        break;

                    try
                    {
                        var adapterVtbl = Marshal.ReadIntPtr(adapter);
                        var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                            Marshal.ReadIntPtr(adapterVtbl, 10 * IntPtr.Size));
                        getDesc1(adapter, out DXGI_ADAPTER_DESC1 desc);
                        if (IsSoftware(desc))
                            continue;
                        string name = string.IsNullOrWhiteSpace(desc.Description)
                            ? $"GPU {i}"
                            : desc.Description.Trim();
                        result.Add(new Adapter((int)i, name));
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }
            }
            finally
            {
                Marshal.Release(factory);
            }

            return result;
        }

        static bool IsSoftware(in DXGI_ADAPTER_DESC1 desc)
        {
            if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0)
                return true;
            if (desc.VendorId == VendorMicrosoft && desc.DeviceId == DeviceWarp)
                return true;
            return desc.Description != null
                && desc.Description.IndexOf("Basic Render", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        [DllImport("dxgi.dll")]
        static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int EnumAdapters1Delegate(IntPtr factory, uint adapter, out IntPtr ppAdapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetDesc1Delegate(IntPtr adapter, out DXGI_ADAPTER_DESC1 desc);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public nuint DedicatedVideoMemory;
            public nuint DedicatedSystemMemory;
            public nuint SharedSystemMemory;
            public long AdapterLuid;
            public uint Flags;
        }
    }
}
