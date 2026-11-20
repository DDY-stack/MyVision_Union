using Models.Structures;
using MyVision.Models;
using MyVision.Models.Camera;
using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Services.Dialogs;
using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace MyVision.ViewModels
{
    public class AutoCalibrationViewModel : BaseDialogViewModel
    {
        public CameraService Cameras { get; }
        public FreeTcpPositioningService Protocol { get; }
        public HalconWindowInfo HalconWindowInfo => Protocol.Preview;
        public string[] Brands => CameraService.BrandList;
        RegionInfo region;
        LocalizationCellInfo cell;
        public MultiPointCalibrationInfo Settings => region?.TemplateMatchingInfo.AutoCalibration;
        public bool CanConfigure => !Protocol.IsCalibrating && !Cameras.IsTriggerGrabMode;
        public string SelectedCameraSn
        {
            get => Settings?.Camera.SerialNumber;
            set
            {
                if (Settings == null || string.IsNullOrWhiteSpace(value) || value == Settings.Camera.SerialNumber) return;
                var camera = Cameras.GetCameraBySn(value);
                if (camera == null) return;
                Settings.Camera = new CameraInfo { SerialNumber = camera.Name, CameraType = camera.Config.CameraType,
                    Exposure = camera.Config.Exposure, Gain = camera.Config.Gain, Timeout = camera.Config.Timeout,
                    ScanType = camera.Config.ScanType, RegisterCallback = false };
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(Settings));
                RaisePropertyChanged(nameof(SavedStatus));
            }
        }
        public string SavedStatus => Settings?.IsValidFor(region.TemplateMatchingInfo) == true
            ? $"已标定：{Settings.CompletedAt:yyyy-MM-dd HH:mm:ss}，RMS {Settings.RmsError:F4}"
            : "当前相机尚无有效标定";
        public DelegateCommand SearchCamerasCmd { get; }
        public DelegateCommand ListenCmd { get; }
        public DelegateCommand StopListenCmd { get; }
        public DelegateCommand BeginCmd { get; }
        public DelegateCommand StopCmd { get; }
        public DelegateCommand SaveSettingsCmd { get; }

        public AutoCalibrationViewModel(CameraService cameras, FreeTcpPositioningService protocol)
        {
            Title = "TCP 自动九点标定";
            Cameras = cameras;
            Protocol = protocol;
            SearchCamerasCmd = new DelegateCommand(() => Execute(() =>
            {
                if (Cameras.IsTriggerGrabMode) throw new InvalidOperationException("请先停止运行，再查询相机。");
                Cameras.CloseAllDevice();
                Cameras.UpdateDeviceList();
                RaisePropertyChanged(nameof(SelectedCameraSn));
            }));
            ListenCmd = new DelegateCommand(() => Execute(Protocol.StartListening));
            StopListenCmd = new DelegateCommand(() => Execute(Protocol.StopListening));
            BeginCmd = new DelegateCommand(() => Execute(() =>
            {
                Protocol.BeginCalibration(cell, region);
                cell.ProcessInfo.FreeTcpRegionKey = region.RegionKey;
            }));
            StopCmd = new DelegateCommand(Protocol.StopCalibration);
            SaveSettingsCmd = new DelegateCommand(() => Execute(() =>
            {
                if (!GlobalData.Instance.Save()) throw new InvalidOperationException("配置保存失败。");
            }));
        }

        public override void OnDialogOpened(IDialogParameters parameters)
        {
            region = parameters.GetValue<RegionInfo>("RegionInfo");
            cell = GlobalData.Instance.proInfo.LocalizationCellInfos.FirstOrDefault(c => c.HalconWindowInfo.Regions.Contains(region));
            Protocol.PropertyChanged += ProtocolChanged;
            region.TemplateMatchingInfo.PropertyChanged += TemplateChanged;
            if (!Protocol.IsCalibrating)
            {
                Protocol.Samples.Clear();
                foreach (var point in Settings.Points) Protocol.Samples.Add(point);
            }
            RaisePropertyChanged(nameof(Settings));
            RaisePropertyChanged(nameof(SelectedCameraSn));
            RaisePropertyChanged(nameof(SavedStatus));
        }
        void TemplateChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(TemplateMatchingInfo.AutoCalibration)) return;
            RaisePropertyChanged(nameof(Settings));
            RaisePropertyChanged(nameof(SavedStatus));
        }
        void ProtocolChanged(object sender, PropertyChangedEventArgs e)
        {
            RaisePropertyChanged(nameof(CanConfigure));
            RaisePropertyChanged(nameof(SavedStatus));
        }
        public override void OnDialogClosed()
        {
            Protocol.StopCalibration();
            Protocol.PropertyChanged -= ProtocolChanged;
            if (region != null) region.TemplateMatchingInfo.PropertyChanged -= TemplateChanged;
            Protocol.Preview.WindowControlWPF = null;
        }
        static void Execute(Action action)
        {
            try { action(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "自动多点标定"); }
        }
    }
}
