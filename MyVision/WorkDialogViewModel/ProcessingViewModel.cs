using HalconDotNet;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using MyVision.Models;
using MyVision.Models.Camera;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Commands;
using Prism.Ioc;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;



namespace MyVision.WorkDialogViewModel
{
    public class ProcessingViewModel:BaseDialogViewModel
    {
        private LocalizationCellInfo localizationCellInfo = new LocalizationCellInfo();
        public LocalizationCellInfo LocalizationCellInfo
        {
            get { return localizationCellInfo; }
            set { SetProperty(ref localizationCellInfo, value); }
        }

        public CameraService CameraService { get; }
        public ObservableCollection<string> CameraSnOptions { get; } = new();
        public IEnumerable<RegionInfo> FreeTcpRegions => LocalizationCellInfo.HalconWindowInfo.Regions
            .Where(r => r.ModeIndex == 2 && r.TemplateMatchingInfo.IsLocateMode);

        public DelegateCommand<string> SelectFolderCmd { get; set; }
        public DelegateCommand TestPositionCmd { get; set; }
        public DelegateCommand SearchCameraCmd { get; set; }
        public DelegateCommand AddModbusTriggerCmd { get; set; }
        public DelegateCommand<ModbusTriggerItem> RemoveModbusTriggerCmd { get; set; }

        public ProcessingViewModel()
            : this(ContainerLocator.Container.Resolve<CameraService>())
        {
        }

        public ProcessingViewModel(CameraService cameraService)
        {
            Title = "流程管理";
            CameraService = cameraService;
            SelectFolderCmd = new DelegateCommand<string>(SelectFolder);
            TestPositionCmd = new DelegateCommand(TestPosition);
            SearchCameraCmd = new DelegateCommand(SearchCamera);
            AddModbusTriggerCmd = new DelegateCommand(AddModbusTrigger);
            RemoveModbusTriggerCmd = new DelegateCommand<ModbusTriggerItem>(RemoveModbusTrigger);
        }


        public void SelectFolder(string mode)
        {
            try
            {
                try
                {
                    var dialog = new CommonOpenFileDialog();
                    dialog.IsFolderPicker = true;
                    if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
                    {
                        if (mode == "image")
                        {
                            LocalizationCellInfo.ProcessInfo.ImageSavePath = dialog.FileName;
                        }
                        else if (mode == "result")
                        {
                            LocalizationCellInfo.ProcessInfo.ResultSavePath = dialog.FileName;
                        }
                        else if (mode == "ngpart")
                        {
                            LocalizationCellInfo.ProcessInfo.NgImagePartSavePath = dialog.FileName;
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void TestPosition()
        {
            try
            {
                OpenFileDialog of = new OpenFileDialog
                {
                    //InitialDirectory = AppDomain.CurrentDomain.BaseDirectory + "SaveImages",
                    Title = "选择图片",
                    Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif|所有文件|*.*",
                    Multiselect = false,
                    RestoreDirectory = true
                };
                if (of.ShowDialog() == true)
                {
                    HOperatorSet.ReadImage(out HObject _Image, of.FileName);
                    LocalizationCellInfo.ProcessInfo.Position(ref _Image);
                    LocalizationCellInfo.HalconWindowInfo.ShowImage(_Image);
                    if (LocalizationCellInfo.ProcessInfo.IsCheckPositionSize
                        && !LocalizationCellInfo.ProcessInfo.IsPositionSizeOk(_Image, out string sizeMsg))
                    {
                        MessageBox.Show("定位裁剪尺寸超差：" + sizeMsg);
                    }
                    _Image.Dispose();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }



        public override void OnDialogClosed()
        {
            var info = LocalizationCellInfo?.CameraInfo;
            if (LocalizationCellInfo?.ProcessInfo.IsFreeTcpTrigger == true)
                info = FreeTcpRegions.FirstOrDefault(r => r.RegionKey == LocalizationCellInfo.ProcessInfo.FreeTcpRegionKey)
                    ?.TemplateMatchingInfo.AutoCalibration.Camera;
            if (info != null && !string.IsNullOrWhiteSpace(info.SerialNumber))
            {
                info.SerialNumber = info.SerialNumber.Trim();
                var camera = CameraService.GetCameraBySn(info.SerialNumber);
                var list = GlobalData.Instance.proInfo.NeedOpenedCameraList;
                var saved = list.FirstOrDefault(c => string.Equals(c.SerialNumber, info.SerialNumber, StringComparison.OrdinalIgnoreCase));
                info.CameraType = camera?.Config?.CameraType ?? saved?.CameraType ?? GlobalData.Instance.sysInfo.CameraType;
                if (saved == null)
                {
                    list.Add(new CameraInfo
                    {
                        SerialNumber = info.SerialNumber,
                        CameraType = string.IsNullOrWhiteSpace(info.CameraType) ? "HikVision" : info.CameraType,
                        Timeout = info.Timeout,
                        ScanType = info.ScanType,
                        Exposure = info.Exposure,
                        Gain = info.Gain
                    });
                }
            }
            GlobalData.Instance.Save();
        }



        public override void OnDialogOpened(IDialogParameters parameters)
        {
            try
            {
                LocalizationCellInfo = parameters.GetValue<LocalizationCellInfo>("LocalizationCellInfo");
                LocalizationCellInfo?.ProcessInfo?.EnsureModbusTriggers(LocalizationCellInfo.ImageID);
                RefreshCameraSnOptions();
                RaisePropertyChanged(nameof(FreeTcpRegions));
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void AddModbusTrigger()
        {
            LocalizationCellInfo?.ProcessInfo?.ModbusTriggers.Add(new ModbusTriggerItem
            {
                Id = LocalizationCellInfo.ImageID ?? ""
            });
        }

        void RemoveModbusTrigger(ModbusTriggerItem item)
        {
            if (item == null)
                return;
            LocalizationCellInfo?.ProcessInfo?.ModbusTriggers.Remove(item);
        }

        void SearchCamera()
        {
            try
            {
                if (!CameraService.CameraList.Any(c => c.IsOpen))
                    CameraService.UpdateDeviceList();
                RefreshCameraSnOptions();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void RefreshCameraSnOptions()
        {
            CameraSnOptions.Clear();
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string sn)
            {
                sn = sn?.Trim();
                if (!string.IsNullOrWhiteSpace(sn) && set.Add(sn))
                    CameraSnOptions.Add(sn);
            }
            foreach (var camera in CameraService.CameraList)
                Add(camera.Name);
            foreach (var info in GlobalData.Instance.proInfo.NeedOpenedCameraList)
                Add(info?.SerialNumber);
            Add(LocalizationCellInfo?.CameraInfo?.SerialNumber);
        }
    }
}
