using GxIAPINET;
using MyVision.Models.Structures;
using Prism.Ioc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace MyVision.Models.Camera
{
    public class DahengCameraManager : ICameraManager
    {
        public List<string> DisplayNameList { get; set; } = new();
        public List<string> SnList { get; set; } = new();
        readonly List<ICameraDevice> cameras = new();

        public List<ICameraDevice> GetCameraList(bool showEmptyMessage = true)
        {
            CloseAllDevice();
            try
            {
                foreach (var info in DahengSdk.EnumDevices())
                    AddCamera(info);
                if (cameras.Count == 0 && showEmptyMessage)
                    MessageBox.Show("未发现大恒相机。请检查网线/USB，并确认 Galaxy 客户端能搜到设备。", "相机");
            }
            catch (Exception ex)
            {
                if (showEmptyMessage)
                    MessageBox.Show("枚举大恒相机失败，请确认已安装对应位数的 Galaxy SDK：" + ex.Message, "相机");
            }
            return cameras.ToList();
        }

        ICameraDevice AddCamera(IGXDeviceInfo info)
        {
            var camera = ContainerLocator.Container.Resolve<ICameraDevice>("Daheng");
            camera.Name = info.GetSN();
            camera.DisplayName = $"{info.GetSN()}|{info.GetModelName()}|Daheng";
            camera.Config = new CameraInfo { SerialNumber = camera.Name, CameraType = "Daheng" };
            cameras.Add(camera);
            DisplayNameList.Add(camera.DisplayName);
            SnList.Add(camera.Name);
            return camera;
        }

        public ICameraDevice GetCameraByConfig(CameraInfo config)
        {
            if (config == null || string.IsNullOrWhiteSpace(config.SerialNumber))
                return null;
            string sn = config.SerialNumber.Trim();
            var camera = cameras.FirstOrDefault(c => string.Equals(c.Name, sn, StringComparison.OrdinalIgnoreCase));
            if (camera == null)
            {
                var info = DahengSdk.EnumDevices().FirstOrDefault(i =>
                    string.Equals(i.GetSN(), sn, StringComparison.OrdinalIgnoreCase));
                if (info == null)
                    return null;
                camera = AddCamera(info);
            }
            camera.Config = config;
            if (!camera.IsOpen)
                camera.Connect(sn);
            return camera;
        }

        public void CloseAllDevice()
        {
            foreach (var camera in cameras)
                camera.Close();
            cameras.Clear();
            DisplayNameList.Clear();
            SnList.Clear();
        }
    }
}
