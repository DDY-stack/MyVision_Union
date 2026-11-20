using HalconDotNet;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Commands;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace MyVision.RegionConfigViewModel
{
    public class RegionConfigViewModel: BaseDialogViewModel
    {
        IDialogService _dialogService { get; set; }
        private IRegionManager _regionManager;


        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get { return regionInfo; }
            set { SetProperty(ref regionInfo, value); }
        }

        private HalconWindowInfo halconWindowInfo = new HalconWindowInfo();
        public HalconWindowInfo HalconWindowInfo
        {
            get { return halconWindowInfo; }
            set { SetProperty(ref halconWindowInfo, value); }
        }

        private string indexStr = "0";
        public string IndexStr
        {
            get { return indexStr; }
            set { SetProperty(ref indexStr, value); }
        }

        private string previewStatus = "";
        public string PreviewStatus
        {
            get { return previewStatus; }
            set { SetProperty(ref previewStatus, value); }
        }

        (int Row, int Column, int Width, int Height) previewSource;
        (double Row, double Column)? previewPointer;
        internal event Action PreviewReplaced;
        bool showMachineCoordinates;
        public bool ShowMachineCoordinates
        {
            get => showMachineCoordinates;
            set => SetProperty(ref showMachineCoordinates, value, RefreshMachineCoordinates);
        }

        string machineCoordinateText = "";
        public string MachineCoordinateText
        {
            get => machineCoordinateText;
            private set => SetProperty(ref machineCoordinateText, value);
        }

        internal string FormatMachineCoordinates(double row, double column)
        {
            var template = RegionInfo.TemplateMatchingInfo;
            var calibration = template.AutoCalibration;
            if (!calibration.IsValidFor(template))
                return "当前相机尚无有效九点标定";
            if (previewSource.Width == 0 || previewSource.Height == 0)
                return "请加载标定相机的原图";
            if (calibration.ImageWidth != previewSource.Width || calibration.ImageHeight != previewSource.Height)
                return "原图尺寸与九点标定不一致";

            var (x, y) = calibration.Transform(row + previewSource.Row, column + previewSource.Column);
            return double.IsFinite(x) && double.IsFinite(y) ? $"机械 X:{x:F4}  Y:{y:F4}" : "机械坐标无效";
        }

        internal void UpdatePreviewPointer(double row, double column)
        {
            previewPointer = (row, column);
            RefreshMachineCoordinates();
        }

        internal void RefreshMachineCoordinates()
        {
            if (!ShowMachineCoordinates)
                return;

            MachineCoordinateText = previewPointer is { } point
                && HalconWindowInfo.MyImageWidth.Length == 1 && HalconWindowInfo.MyImageHeight.Length == 1
                && point.Row >= 0 && point.Row < HalconWindowInfo.MyImageHeight.I
                && point.Column >= 0 && point.Column < HalconWindowInfo.MyImageWidth.I
                ? FormatMachineCoordinates(point.Row, point.Column)
                : "机械 X:—  Y:—";
        }

        Dictionary<int, string> ViewDic = new Dictionary<int, string>();

        public bool _isRegionManagerUpDate = false;
        private bool _suppressModeChanged;
        private bool _dialogClosed;

        public DelegateCommand ModeChangedCmd { get; set; }
        public DelegateCommand ClearReduceRegionCmd { get; set; }
        public DelegateCommand PaintReduceRegionCmd { get; set; }
        public DelegateCommand PersonalizationCmd { get; set; }

        public RegionConfigViewModel(IRegionManager regionManager, IDialogService dialogService)
        {
            _regionManager = regionManager.CreateRegionManager();
            _dialogService = dialogService;
            Title = "区域参数";
            CreateDic();
            ModeChangedCmd = new DelegateCommand(ModeChanged);
            PaintReduceRegionCmd = new DelegateCommand(PaintReduceRegion);
            HalconWindowInfo.LoadImageCmd = new DelegateCommand(() =>
            {
                var previousImage = HalconWindowInfo.MyImage;
                HalconWindowInfo.LoadImage();
                if (!ReferenceEquals(previousImage, HalconWindowInfo.MyImage))
                {
                    previewSource = HalconWindowInfo.MyImageWidth.Length == 1 && HalconWindowInfo.MyImageHeight.Length == 1
                        ? (0, 0, HalconWindowInfo.MyImageWidth.I, HalconWindowInfo.MyImageHeight.I)
                        : default;
                    previewPointer = null;
                    RefreshMachineCoordinates();
                    PreviewReplaced?.Invoke();
                }
                if (HalconWindowInfo.MyImage != null && HalconWindowInfo.MyImage.IsInitialized())
                    PreviewStatus = "";
            });
            HalconWindowInfo.ClearAllCmd = new DelegateCommand(() =>
            {
                HalconWindowInfo.ClearAll();
                PreviewReplaced?.Invoke();
            });
            HalconWindowInfo.SaveReduceRegionCmd = new DelegateCommand(() =>
            {
                HalconWindowInfo.SaveReduceRegion();
                SyncReduceRois();
                DisplayReducePreview();
            });
            ClearReduceRegionCmd = new DelegateCommand(() =>
            {
                HalconWindowInfo.ClearReduceDrawingObjects();
                HalconWindowInfo.ReduceRoiList.Clear();
                SyncReduceRois();
                DisplayReducePreview();
            });
            PersonalizationCmd = new DelegateCommand(() =>
            {
                try
                {
                    DialogParameters dialogParameters = new DialogParameters();
                    dialogParameters.Add("RegionInfo", RegionInfo);
                    dialogParameters.Add("HalconWindowInfo", HalconWindowInfo);
                    dialogParameters.Add("LocalizationCellInfo", GlobalData.Instance.proInfo.LocalizationCellInfos
                        .FirstOrDefault(c => c.HalconWindowInfo.Regions.Contains(RegionInfo)));
                    dialogService.Show("PersonalizationView", dialogParameters, callback => { });

                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
        }

        async void InitializeWindow()
        {
            try
            {
                if (HalconWindowInfo.MyImage == null || !HalconWindowInfo.MyImage.IsInitialized())
                    return;
                while (!_dialogClosed && HalconWindowInfo.WindowControlWPF?.HalconWindow == null)
                    await Task.Delay(100);
                if (_dialogClosed)
                    return;
                if (HalconWindowInfo.MyImage == null || !HalconWindowInfo.MyImage.IsInitialized())
                    return;
                DisplayReducePreview();
                HalconWindowInfo.WindowControlWPF.SetFullImagePart();
            }
            catch (Exception ex)
            {
                if (!_dialogClosed)
                    MessageBox.Show("显示区域图像时发生错误: " + ex.Message);
            }
        }

        void DisplayReducePreview()
        {
            HalconWindowInfo.DisplayReduceRegions();
            PreviewReplaced?.Invoke();
        }

        void SyncReduceRois()
        {
            RegionInfo.ReduceRois.Clear();
            RegionInfo.ReduceRois.AddRange(HalconWindowInfo.ReduceRoiList);
            RegionInfo.ImageDiffInfo?.ClearCache();
        }

        void PaintReduceRegion()
        {
            try
            {
                if (HalconWindowInfo.MyImage == null || !HalconWindowInfo.MyImage.IsInitialized())
                {
                    MessageBox.Show("请先加载工作区域图像");
                    return;
                }
                HOperatorSet.CountObj(HalconWindowInfo.MyImage, out HTuple imageCount);
                using (imageCount)
                {
                    if (imageCount.I == 0)
                    {
                        MessageBox.Show("请先加载工作区域图像");
                        return;
                    }
                }

                // 初始区域包含已经保存的涂抹区以及当前正在编辑的几何 ROI。
                using var initialRegion = RegionInfo.UnionRegion(HalconWindowInfo.GetReduceRoisForEditing());
                var parameters = new DialogParameters
                {
                    { "Image", HalconWindowInfo.MyImage },
                    { "IsReduceRegion", true },
                    { "ReduceRegion", initialRegion }
                };
                _dialogService.ShowDialog("MakeTemplateView", parameters, result =>
                {
                    if (result.Result != ButtonResult.OK || !result.Parameters.ContainsKey("ReduceRoi"))
                        return;
                    var roi = result.Parameters.GetValue<RoiInfo>("ReduceRoi");
                    HalconWindowInfo.ClearReduceDrawingObjects();
                    HalconWindowInfo.ReduceRoiList.Clear();
                    if (roi != null)
                        HalconWindowInfo.ReduceRoiList.Add(roi);
                    SyncReduceRois();
                    DisplayReducePreview();
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show("编辑屏蔽区域时发生错误: " + ex.Message);
            }
        }

        void CreateDic()
        {
            ViewDic.Add(0, "GetImageModeView");
            ViewDic.Add(1, "DeepLearningModeView");
            ViewDic.Add(2, "FindModelModeView");
            ViewDic.Add(3, "HDevProcedureModeView");
            ViewDic.Add(4, "ImageDiffModeView");
            ViewDic.Add(5, "GrabEdgeModeView");
        }

        void ModeChanged()
        {
            if (_suppressModeChanged)
                return;
            try
            {
                if (!_isRegionManagerUpDate)
                {
                    var window = Application.Current.Windows.OfType<DialogWindow>().FirstOrDefault(w => ReferenceEquals(w.DataContext, this));
                    RegionManager.SetRegionManager(window, _regionManager);
                    RegionManager.UpdateRegions();
                    _isRegionManagerUpDate = true;
                }
                if (RegionInfo.ModeIndex == 5)
                {
                    if (!RegionInfo.DeepLearningInfo.IsGrabEdgeAlgorithm)
                        RegionInfo.DeepLearningInfo.AlgorithmIndex = 3;
                }
                else if (RegionInfo.ModeIndex == 1 && RegionInfo.DeepLearningInfo.IsGrabEdgeAlgorithm)
                    RegionInfo.DeepLearningInfo.AlgorithmIndex = 0;
                var parameters = new NavigationParameters();
                parameters.Add("RegionInfo", RegionInfo);
                parameters.Add("IRegionManager", _regionManager);
                parameters.Add("HalconWindowInfo", HalconWindowInfo);
                parameters.Add("RegionConfig", this);
                _regionManager.RequestNavigate("ModeRegion", ViewDic[RegionInfo.ModeIndex], parameters);
            }
            catch (Exception ex)
            {
                MessageBox.Show("切换模式时发生错误: " + ex.Message);
            }

        }

        void OnRegionInfoPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RegionInfo.ModeIndex))
            {
                if (RegionInfo.ModeIndex != 2)
                    ShowMachineCoordinates = false;
                ModeChanged();
            }
        }

        void UnsubscribeRegionInfo()
        {
            if (regionInfo != null)
            {
                regionInfo.PropertyChanged -= OnRegionInfoPropertyChanged;
                if (regionInfo.TemplateMatchingInfo is { } template)
                    template.PropertyChanged -= OnTemplateMatchingInfoPropertyChanged;
            }
        }

        void OnTemplateMatchingInfoPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RegionInfo.TemplateMatchingInfo.IsLocateMode) && !RegionInfo.TemplateMatchingInfo.IsLocateMode)
                ShowMachineCoordinates = false;
        }

        public override void OnDialogClosed()
        {
            try
            {
                _dialogClosed = true;
                UnsubscribeRegionInfo();
                _isRegionManagerUpDate = false;
                SyncReduceRois();
                RegionInfo.ImageId = IndexStr.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                                        .Select(item => item.Trim())
                                        .ToList()
                                        .Distinct().ToList();
                LocalizationCellInfo.SyncMirrorRegionImageIds(RegionInfo);
                GlobalData.Instance.Save();
                HalconWindowInfo.MyImage?.Dispose();
                HalconWindowInfo.MyImage = new HObject();
                HalconWindowInfo.ClearAll();
            }
            catch(Exception ex)
            {
                MessageBox.Show("关闭窗口时发生错误: " + ex.Message);
            }
        }

        public override void OnDialogOpened(IDialogParameters parameters)
        {
            try
            {
                _dialogClosed = false;
                UnsubscribeRegionInfo();
                _isRegionManagerUpDate = false;
                _suppressModeChanged = true;
                RegionInfo = parameters.GetValue<RegionInfo>("RegionInfo");
                previewSource = parameters.GetValue<(int Row, int Column, int Width, int Height)>("PreviewSource");
                previewPointer = null;
                ShowMachineCoordinates = false;
                RegionInfo.NormalizeMode();
                RegionInfo.PropertyChanged += OnRegionInfoPropertyChanged;
                if (RegionInfo.TemplateMatchingInfo is { } template)
                    template.PropertyChanged += OnTemplateMatchingInfoPropertyChanged;
                // 参数预览独立持有图像，关闭窗口不会释放主窗口或调用方的图像。
                HalconWindowInfo.MyImage?.Dispose();
                HalconWindowInfo.MyImage = new HObject();
                HalconWindowInfo.MyImageWidth?.Dispose();
                HalconWindowInfo.MyImageHeight?.Dispose();
                HalconWindowInfo.MyImageWidth = new HTuple();
                HalconWindowInfo.MyImageHeight = new HTuple();
                HObject preview = parameters.GetValue<HObject>("Image");
                PreviewStatus = parameters.GetValue<string>("PreviewStatus") ?? "";
                if (preview != null && preview.IsInitialized())
                {
                    HOperatorSet.CountObj(preview, out HTuple imageCount);
                    using (imageCount)
                    {
                        if (imageCount.I > 0)
                            HOperatorSet.CopyObj(preview, out HalconWindowInfo.MyImage, 1, -1);
                    }
                }
                if (HalconWindowInfo.MyImage != null && HalconWindowInfo.MyImage.IsInitialized())
                    HOperatorSet.GetImageSize(HalconWindowInfo.MyImage, out HalconWindowInfo.MyImageWidth, out HalconWindowInfo.MyImageHeight);
                HalconWindowInfo.ReduceRoiList=RegionInfo.ReduceRois.ToList();
                if (RegionInfo.ImageId == null || RegionInfo.ImageId.Count == 0)
                    RegionInfo.ImageId = new List<string> { "0" };
                IndexStr = string.Join("，", RegionInfo.ImageId);
                _suppressModeChanged = false;
                ModeChanged();
                InitializeWindow();
            }
            catch(Exception ex)
            {
                _suppressModeChanged = false;
                MessageBox.Show("打开窗口时发生错误: " + ex.Message);
            }
        }
    }
}
