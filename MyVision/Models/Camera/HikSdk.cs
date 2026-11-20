using MvCameraControl;
using System;
using System.Collections.Generic;
using System.IO;

namespace MyVision.Models.Camera
{
    static class HikSdk
    {
        public static readonly DeviceTLayerType CommonLayers =
            DeviceTLayerType.MvGigEDevice | DeviceTLayerType.MvUsbDevice;

        public static readonly DeviceTLayerType AllLayers =
            DeviceTLayerType.MvGigEDevice | DeviceTLayerType.MvUsbDevice
            | DeviceTLayerType.MvGenTLGigEDevice | DeviceTLayerType.MvGenTLCXPDevice
            | DeviceTLayerType.MvGenTLCameraLinkDevice | DeviceTLayerType.MvGenTLXoFDevice;

        static HikSdk()
        {
            EnsureNativePath();
            SDKSystem.Initialize();
        }

        public static void EnsureReady()
        {
            // 触发静态构造
        }

        static void EnsureNativePath()
        {
            string runtime = Environment.Is64BitProcess
                ? @"C:\Program Files (x86)\Common Files\MVS\Runtime\Win64_x64"
                : @"C:\Program Files (x86)\Common Files\MVS\Runtime\Win32_i86";
            if (!Directory.Exists(runtime))
                return;
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (path.IndexOf(runtime, StringComparison.OrdinalIgnoreCase) >= 0)
                return;
            Environment.SetEnvironmentVariable("PATH", runtime + ";" + path);
        }

        public static int EnumDevices(out List<IDeviceInfo> deviceInfos)
        {
            deviceInfos = new List<IDeviceInfo>();
            int result = DeviceEnumerator.EnumDevices(CommonLayers, out deviceInfos);
            if (result == MvError.MV_OK && deviceInfos != null && deviceInfos.Count > 0)
                return result;

            result = DeviceEnumerator.EnumDevices(AllLayers, out deviceInfos);
            return result;
        }
    }
}
