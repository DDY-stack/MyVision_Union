using MyVision.Models;
using MyVision.Models.Camera;
using MyVision.Models.Structures;
using Prism.Commands;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace MyVision.ViewModels
{
    public class CameraViewModel : BaseDialogViewModel
    {
        public CameraService CameraService { get; }
        public string[] BrandList => CameraService.BrandList;
        public CameraScanType[] ScanTypes { get; } = (CameraScanType[])Enum.GetValues(typeof(CameraScanType));

        private int devSelectedIndex;
        public int DevSelectedIndex
        {
            get => devSelectedIndex;
            set => SetProperty(ref devSelectedIndex, value);
        }

        private ObservableCollection<string> openedCameraList = new();
        public ObservableCollection<string> OpenedCameraList
        {
            get => openedCameraList;
            set => SetProperty(ref openedCameraList, value);
        }

        private string selectedDevNum;
        public string SelectedDevNum
        {
            get => selectedDevNum;
            set => SetProperty(ref selectedDevNum, value);
        }

        private bool continuous;
        public bool Continuous
        {
            get => continuous;
            set => SetProperty(ref continuous, value);
        }

        private bool openFlag;
        public bool OpenFlag
        {
            get => openFlag;
            set => SetProperty(ref openFlag, value);
        }

        private bool grabbing;
        public bool Grabbing
        {
            get => grabbing;
            set => SetProperty(ref grabbing, value);
        }

        private double exposure = 5000;
        public double Exposure
        {
            get => exposure;
            set => SetProperty(ref exposure, value);
        }

        private double gain;
        public double Gain
        {
            get => gain;
            set => SetProperty(ref gain, value);
        }

        public DelegateCommand LoadedCmd { get; }
        public DelegateCommand SearchDeviceCmd { get; }
        public DelegateCommand OpenDeviceCmd { get; }
        public DelegateCommand CloseDeviceCmd { get; }
        public DelegateCommand StartGrabCmd { get; }
        public DelegateCommand StopGrabCmd { get; }
        public DelegateCommand TriggerExecCmd { get; }
        public DelegateCommand ContinuesDebugCmd { get; }
        public DelegateCommand SelectionChangedCmd { get; }
        public DelegateCommand OpenedSelectionChangedCmd { get; }
        public DelegateCommand BrandChangedCmd { get; }
        public DelegateCommand SetParamCmd { get; }
        public DelegateCommand AddOpenedCmd { get; }
        public DelegateCommand<CameraInfo> RemoveOpenedCmd { get; }
        public DelegateCommand SaveListCmd { get; }

        public CameraViewModel(CameraService cameraService)
        {
            Title = "相机配置";
            CameraService = cameraService;
            Dispatcher.CurrentDispatcher.ShutdownStarted += (_, _) => CameraService.CloseAllDevice();

            LoadedCmd = new DelegateCommand(OnLoaded);
            SearchDeviceCmd = new DelegateCommand(SearchDevice);
            OpenDeviceCmd = new DelegateCommand(OpenDevice);
            CloseDeviceCmd = new DelegateCommand(CloseDevice);
            StartGrabCmd = new DelegateCommand(() => RunCameraAction(StartGrab));
            StopGrabCmd = new DelegateCommand(() => RunCameraAction(StopGrab));
            TriggerExecCmd = new DelegateCommand(() => RunCameraAction(() => CameraService.Snap(CurrentSn())));
            ContinuesDebugCmd = new DelegateCommand(() => RunCameraAction(ToggleContinuous));
            SelectionChangedCmd = new DelegateCommand(SyncFlagsFromIndex);
            OpenedSelectionChangedCmd = new DelegateCommand(SyncFlagsFromOpened);
            BrandChangedCmd = new DelegateCommand(() => { });
            SetParamCmd = new DelegateCommand(() => RunCameraAction(SetParam));
            AddOpenedCmd = new DelegateCommand(AddOpened);
            RemoveOpenedCmd = new DelegateCommand<CameraInfo>(RemoveOpened);
            SaveListCmd = new DelegateCommand(() => GlobalData.Instance.Save());
        }

        void OnLoaded()
        {
            try
            {
                if (CameraService.CameraList.Count == 0)
                {
                    if (CameraService.CollectProjectCameraConfigs().Count > 0)
                        CameraService.OpenProjectCameras();
                    else
                        CameraService.UpdateDeviceList();
                }
                OpenedCameraList.Clear();
                foreach (var item in CameraService.CameraList.Where(c => c.IsOpen))
                    AddOpenedSn(item.Name);
                SyncFlagsFromIndex();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void SearchDevice()
        {
            try
            {
                CameraService.CloseAllDevice();
                OpenedCameraList.Clear();
                var list = CameraService.UpdateDeviceList();
                if (list.Count > 0)
                    DevSelectedIndex = 0;
                SyncFlagsFromIndex();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void OpenDevice()
        {
            try
            {
                string sn = CurrentSn();
                if (string.IsNullOrWhiteSpace(sn))
                    return;
                CameraService.Connect(sn);
                if (CameraService.GetCameraBySn(sn)?.IsOpen != true)
                    return;
                AddOpenedSn(sn);
                EnsureConfig(sn);
                GlobalData.Instance.Save();
                SyncFlagsFromIndex();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void CloseDevice()
        {
            try
            {
                string sn = CurrentSn();
                CameraService.Close(sn);
                OpenedCameraList.Remove(sn);
                SyncFlagsFromIndex();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void StartGrab()
        {
            CameraService.Start(CurrentSn());
            SyncFlagsFromIndex();
        }

        void StopGrab()
        {
            CameraService.Stop(CurrentSn());
            SyncFlagsFromIndex();
        }

        void ToggleContinuous()
        {
            CameraService.ChangeMode(CurrentSn(), Continuous);
            SyncFlagsFromIndex();
        }

        void SetParam()
        {
            string sn = CurrentSn();
            CameraService.SetParameter(sn, Exposure, Gain);
            var cfg = FindConfig(sn);
            if (cfg != null)
            {
                var applied = CameraService.GetCameraBySn(sn)?.Config;
                cfg.Exposure = applied?.Exposure ?? Exposure;
                cfg.Gain = applied?.Gain ?? Gain;
            }
            SyncFlagsFromIndex();
        }

        static void RunCameraAction(Action action)
        {
            try { action(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "相机"); }
        }

        void AddOpened()
        {
            EnsureConfig(CurrentSn());
        }

        void RemoveOpened(CameraInfo info)
        {
            if (info != null)
                GlobalData.Instance.proInfo.NeedOpenedCameraList.Remove(info);
        }

        void SyncFlagsFromOpened()
        {
            if (string.IsNullOrWhiteSpace(SelectedDevNum))
                return;
            DevSelectedIndex = CameraService.Sn2Index(SelectedDevNum);
            SyncFlagsFromIndex();
        }

        void SyncFlagsFromIndex()
        {
            var camera = CameraService.Index2Camera(DevSelectedIndex);
            if (camera == null)
            {
                OpenFlag = false;
                Grabbing = false;
                return;
            }
            OpenFlag = camera.IsOpen;
            Grabbing = camera.IsSnap;
            Continuous = camera.Continuous;
            Exposure = camera.Config?.Exposure ?? Exposure;
            Gain = camera.Config?.Gain ?? Gain;
        }

        void AddOpenedSn(string sn)
        {
            if (!string.IsNullOrWhiteSpace(sn) && !OpenedCameraList.Contains(sn))
                OpenedCameraList.Add(sn);
        }

        string CurrentSn() => CameraService.Index2Sn(DevSelectedIndex);

        static CameraInfo FindConfig(string sn)
        {
            return GlobalData.Instance.proInfo.NeedOpenedCameraList
                .FirstOrDefault(c => string.Equals(c.SerialNumber?.Trim(), sn?.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        void EnsureConfig(string sn)
        {
            if (string.IsNullOrWhiteSpace(sn) || FindConfig(sn) != null)
                return;
            var camera = CameraService.GetCameraBySn(sn);
            var config = camera?.Config ?? new CameraInfo
            {
                CameraType = GlobalData.Instance.sysInfo.CameraType
            };
            config.SerialNumber = sn;
            GlobalData.Instance.proInfo.NeedOpenedCameraList.Add(config);
        }
    }
}
