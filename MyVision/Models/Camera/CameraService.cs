using HalconDotNet;
using MyVision.Models.Structures;
using Prism.Ioc;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

namespace MyVision.Models.Camera
{
    public class CameraService : BindableBase
    {
        public static readonly string[] BrandList = { "HikVision", "Daheng", "Dahua", "MindVision" };

        public ObservableCollection<ICameraDevice> CameraList { get; } = new();
        public List<string> SnList { get; } = new();

        private ObservableCollection<string> displayNameList = new();
        public ObservableCollection<string> DisplayNameList
        {
            get => displayNameList;
            set => SetProperty(ref displayNameList, value);
        }

        ICameraManager ResolveManager(string brand)
        {
            brand = string.IsNullOrWhiteSpace(brand) ? "HikVision" : brand;
            try
            {
                return ContainerLocator.Container.Resolve<ICameraManager>(brand);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"{brand} 相机不可用：{ex.Message}", ex);
            }
        }

        public List<ICameraDevice> UpdateDeviceList(bool showEmptyMessage = true)
        {
            try
            {
                var manager = ResolveManager(GlobalData.Instance.sysInfo.CameraType);
                var cameras = manager.GetCameraList(showEmptyMessage) ?? new List<ICameraDevice>();
                ReplaceList(cameras, manager);
                return cameras;
            }
            catch (Exception ex)
            {
                if (showEmptyMessage)
                    MessageBox.Show(ex.Message);
                return new List<ICameraDevice>();
            }
        }

        public List<ICameraDevice> GetDeviceListByConfig()
        {
            return OpenProjectCameras();
        }

        public static bool ProjectUsesModbusTrigger()
        {
            var cells = GlobalData.Instance.proInfo?.LocalizationCellInfos;
            return cells != null && cells.Any(c => c?.ProcessInfo?.IsModbusTrigger == true
                || c?.ProcessInfo?.IsFreeTcpTrigger == true);
        }

        /// <summary>
        /// Modbus 与 TCP 自由协议需要相机。原 TCP 读本地图时不枚举、不弹窗。
        /// </summary>
        public void OpenProjectCamerasIfNeeded()
        {
            if (ProjectUsesModbusTrigger())
                OpenProjectCameras();
            else
                CloseAllDevice();
        }

        /// <summary>
        /// 先查询在线相机，再按项目绑定的序列号打开。不必先手动点「查询设备」。
        /// </summary>
        public List<ICameraDevice> OpenProjectCameras()
        {
            CloseAllDevice();
            var configs = CollectProjectCameraConfigs();
            var enumerated = configs.Count == 0 ? UpdateDeviceList(showEmptyMessage: false)
                : UpdateProjectDeviceList(configs);
            if (configs.Count == 0)
            {
                UiLog.Post(enumerated.Count == 0
                    ? "已查询相机：未发现在线设备。当前项目也未绑定序列号。"
                    : $"已查询到 {enumerated.Count} 台相机。当前项目未绑定序列号，不会自动打开。请在流程管理或相机配置中选择后保存项目。");
                return enumerated;
            }

            var missing = new List<string>();
            var opened = 0;
            foreach (var config in configs)
            {
                try
                {
                    var camera = GetCameraBySn(config.SerialNumber);
                    if (camera == null)
                    {
                        missing.Add(config.SerialNumber);
                        continue;
                    }
                    camera.Config = config;
                    if (!camera.IsOpen)
                        camera.Connect(config.SerialNumber);
                    if (camera.IsOpen)
                    {
                        opened++;
                        EnsureOpenedList(config);
                    }
                    else
                    {
                        missing.Add(config.SerialNumber);
                    }
                }
                catch (Exception ex)
                {
                    missing.Add($"{config.SerialNumber}: {ex.Message}");
                }
            }

            UiLog.Post($"项目相机：查询到 {enumerated.Count} 台，已打开 {opened} 台。");
            if (missing.Count > 0)
                MessageBox.Show("以下绑定相机未能打开：\n" + string.Join("\n", missing));
            return CameraList.Where(c => c.IsOpen).ToList();
        }

        List<ICameraDevice> UpdateProjectDeviceList(List<CameraInfo> configs)
        {
            var cameras = new List<ICameraDevice>();
            foreach (string brand in configs.Select(c => c.CameraType).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var manager = ResolveManager(brand);
                    cameras.AddRange(manager.GetCameraList());
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "相机");
                }
            }
            CameraList.Clear();
            SnList.Clear();
            DisplayNameList.Clear();
            foreach (var camera in cameras)
            {
                CameraList.Add(camera);
                SnList.Add(camera.Name);
                DisplayNameList.Add(camera.DisplayName);
            }
            return cameras;
        }

        static void EnsureOpenedList(CameraInfo config)
        {
            var list = GlobalData.Instance.proInfo.NeedOpenedCameraList;
            if (list.Any(c => string.Equals(c.SerialNumber, config.SerialNumber, StringComparison.OrdinalIgnoreCase)))
                return;
            list.Add(config);
        }

        public static List<CameraInfo> CollectProjectCameraConfigs()
        {
            var map = new Dictionary<string, CameraInfo>(StringComparer.OrdinalIgnoreCase);
            void Add(CameraInfo info)
            {
                if (info == null || string.IsNullOrWhiteSpace(info.SerialNumber))
                    return;
                string sn = info.SerialNumber.Trim();
                info.SerialNumber = sn;
                if (!map.ContainsKey(sn))
                    map[sn] = info;
            }
            foreach (var info in GlobalData.Instance.proInfo.NeedOpenedCameraList)
                Add(info);
            foreach (var cell in GlobalData.Instance.proInfo.LocalizationCellInfos)
            {
                if (cell.ProcessInfo.IsFreeTcpTrigger)
                    foreach (var region in cell.HalconWindowInfo.Regions.Where(r => r.IsRun && r.ModeIndex == 2
                        && r.RegionKey == cell.ProcessInfo.FreeTcpRegionKey))
                        Add(region.TemplateMatchingInfo.AutoCalibration.Camera);
                else
                    Add(cell.CameraInfo);
            }
            return map.Values.ToList();
        }

        public ICameraDevice GetCameraBySn(string sn)
        {
            if (string.IsNullOrWhiteSpace(sn))
                return null;
            sn = sn.Trim();
            return CameraList.FirstOrDefault(t => string.Equals(t.Name, sn, StringComparison.OrdinalIgnoreCase));
        }

        public void Connect(string sn)
        {
            var camera = GetCameraBySn(sn);
            if (camera == null)
                return;
            if (!camera.IsOpen)
            {
                var config = CollectProjectCameraConfigs().FirstOrDefault(c =>
                    string.Equals(c.SerialNumber, sn.Trim(), StringComparison.OrdinalIgnoreCase));
                if (config != null)
                    camera.Config = config;
                camera.Connect(sn);
            }
        }

        void ReplaceList(List<ICameraDevice> cameras, ICameraManager manager)
        {
            CameraList.Clear();
            SnList.Clear();
            DisplayNameList.Clear();
            foreach (var camera in cameras)
            {
                CameraList.Add(camera);
                SnList.Add(camera.Name);
            }
            foreach (var name in manager.DisplayNameList)
                DisplayNameList.Add(name);
        }

        public string Index2Sn(int index)
        {
            return index >= 0 && index < SnList.Count ? SnList[index] : "";
        }

        public int Sn2Index(string sn) => SnList.IndexOf(sn);

        public ICameraDevice Index2Camera(int index) => GetCameraBySn(Index2Sn(index));

        public bool IsTriggerGrabMode { get; private set; }

        /// <summary>
        /// 开始运行：关闭连续预览/回调，只在触发时采图。
        /// </summary>
        public void EnterTriggerGrabMode()
        {
            IsTriggerGrabMode = true;
            foreach (var camera in CameraList.ToList())
            {
                try { camera.ChangeMode(false); }
                catch { }
            }
        }

        public void ExitTriggerGrabMode()
        {
            IsTriggerGrabMode = false;
        }

        public void Close(string sn) => GetCameraBySn(sn)?.Close();
        public void Start(string sn) => GetCameraBySn(sn)?.Start();
        public void Stop(string sn) => GetCameraBySn(sn)?.Stop();
        public void Snap(string sn)
        {
            var camera = GetCameraBySn(sn);
            if (camera == null || !camera.IsOpen) return;
            var light = LightService.ForCamera(sn);
            if (light?.IsLight != true) { camera.Snap(); return; }
            using var image = LightService.Capture(light, () => camera.GrabFresh(camera.Config.Timeout));
            if (image != null)
                ContainerLocator.Container.Resolve<ICameraObservable>()
                    .Notify(new CameraFrame { SerialNumber = sn, Image = image });
        }

        public void ChangeMode(string sn, bool continuous)
        {
            if (continuous && IsTriggerGrabMode)
            {
                MessageBox.Show("运行中已关闭连续预览，请先停止运行。");
                return;
            }
            GetCameraBySn(sn)?.ChangeMode(continuous);
        }

        public void SetParameter(string sn, double exposure, double gain)
        {
            GetCameraBySn(sn)?.SetParameter(new CameraParameter { Exposure = exposure, Gain = gain });
        }

        public HObject GetHImage(string sn, uint timeout)
        {
            return LightService.Capture(LightService.ForCamera(sn), () => GetCameraBySn(sn)?.GetHImage(timeout));
        }

        public HObject Grab(CameraInfo info, LightInfo light = null)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.SerialNumber))
                return null;
            var camera = GetCameraBySn(info.SerialNumber);
            if (camera == null)
                return null;
            if (!camera.IsOpen)
                camera.Connect(info.SerialNumber);
            if (camera.Continuous)
                camera.ChangeMode(false);
            if (!camera.IsSnap)
                camera.Start();
            uint timeout = info.Timeout == 0 ? 3000 : info.Timeout;
            var lighting = light ?? LightService.ForCamera(info.SerialNumber);
            return LightService.Capture(lighting, () => lighting?.IsLight == true
                ? camera.GrabFresh(timeout) : camera.GetHImage(timeout));
        }

        public void CloseAllDevice()
        {
            foreach (var camera in CameraList)
            {
                try { camera.Close(); } catch { }
            }
            CameraList.Clear();
            DisplayNameList.Clear();
            SnList.Clear();
        }
    }
}
