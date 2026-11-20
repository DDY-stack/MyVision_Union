using MvCameraControl;
using MyVision.Models.Structures;
using Prism.Ioc;
using System.Collections.Generic;
using System.Windows;

namespace MyVision.Models.Camera
{
    public class HikCameraManager : ICameraManager
    {
        public List<string> DisplayNameList { get; set; } = new();
        public List<string> SnList { get; set; } = new();

        readonly List<ICameraDevice> list = new();

        public HikCameraManager()
        {
            HikSdk.EnsureReady();
        }

        public List<ICameraDevice> GetCameraList(bool showEmptyMessage = true)
        {
            list.Clear();
            DisplayNameList = new List<string>();
            SnList = new List<string>();

            int result = HikSdk.EnumDevices(out var deviceInfos);
            if (result != MvError.MV_OK)
            {
                if (showEmptyMessage)
                    MessageBox.Show($"枚举相机失败，错误码 0x{result:X8}。请确认已安装 MVS 且相机已连接。");
                return list;
            }
            if (deviceInfos == null || deviceInfos.Count == 0)
            {
                if (showEmptyMessage)
                    MessageBox.Show("未发现海康相机。请检查网线/USB、网卡 GigE 设置，并确认 MVS 客户端能搜到设备。");
                return list;
            }

            foreach (var info in deviceInfos)
            {
                var camera = ContainerLocator.Container.Resolve<ICameraDevice>("HikVision");
                camera.Name = info.SerialNumber;
                camera.DisplayName = $"{info.SerialNumber}|{info.ModelName}|{info.ManufacturerName}";
                list.Add(camera);
                DisplayNameList.Add(camera.DisplayName);
                SnList.Add(info.SerialNumber);
            }
            return list;
        }

        public ICameraDevice GetCameraByConfig(CameraInfo config)
        {
            if (config == null || string.IsNullOrWhiteSpace(config.SerialNumber))
                return null;

            int result = HikSdk.EnumDevices(out var deviceInfos);
            if (result != MvError.MV_OK || deviceInfos == null)
                return null;

            foreach (var info in deviceInfos)
            {
                if (info.SerialNumber != config.SerialNumber)
                    continue;
                var camera = ContainerLocator.Container.Resolve<ICameraDevice>("HikVision");
                camera.Config = config;
                camera.Name = info.SerialNumber;
                camera.DisplayName = $"{info.SerialNumber}|{info.ModelName}|{info.ManufacturerName}";
                camera.Connect(info.SerialNumber);
                if (!list.Contains(camera))
                    list.Add(camera);
                if (!DisplayNameList.Contains(camera.DisplayName))
                    DisplayNameList.Add(camera.DisplayName);
                if (!SnList.Contains(config.SerialNumber))
                    SnList.Add(config.SerialNumber);
                return camera;
            }
            return null;
        }

        public void CloseAllDevice()
        {
            foreach (var item in list)
                item.Close();
        }
    }
}
