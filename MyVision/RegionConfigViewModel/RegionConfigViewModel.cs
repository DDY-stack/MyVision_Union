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

        internal event Action PreviewReplaced;
        public bool _isRegionManagerUpDate = false;
        private bool _suppressModeChanged;
        private bool _dialogClosed;
        private bool _loadedFullImage;

        public DelegateCommand ClearReduceRegionCmd { get; set; }
        public DelegateCommand PaintReduceRegionCmd { get; set; }

        public RegionConfigViewModel(IRegionManager regionManager, IDialogService dialogService)
        {
            _regionManager = regionManager.CreateRegionManager();
            _dialogService = dialogService;
            Title = "区域参数";
            PaintReduceRegionCmd = new DelegateCommand(PaintReduceRegion);
            HalconWindowInfo.LoadImageCmd = new DelegateCommand(() =>
            {
                var previousImage = HalconWindowInfo.MyImage;
                HalconWindowInfo.LoadImage();
                if (!ReferenceEquals(previousImage, HalconWindowInfo.MyImage))
                {
                    _loadedFullImage = true;
                    CropLoadedGuangxunPreview();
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
        }

        void CropLoadedGuangxunPreview()
        {
            if (!_loadedFullImage || !GuangxunToolInfo.Supports(RegionInfo.ModeIndex))
                return;
            _loadedFullImage = false;
            try
            {
                using var crop = RegionInfo.GetConfigurationImage(HalconWindowInfo.MyImage);
                if (crop.IsInitialized() && HalconWindowInfo.ShowImage(crop))
                {
                    HalconWindowInfo.DisplayReduceRegions();
                    HalconWindowInfo.WindowControlWPF.SetFullImagePart();
                    PreviewStatus = "";
                    return;
                }
                PreviewStatus = "所选图像与工作区域没有交集。请加载与该区域对应的工位图。";
            }
            catch (Exception ex)
            {
                PreviewStatus = "准备区域预览失败：" + ex.Message;
            }
            HalconWindowInfo.MyImage?.Dispose();
            HalconWindowInfo.MyImage = new HObject();
            HalconWindowInfo.WindowControlWPF?.HalconWindow?.ClearWindow();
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
                string view = RegionInfo.ModeIndex switch
                {
                    0 => "GetImageModeView",
                    1 => "DeepLearningModeView",
                    2 => "FindModelModeView",
                    GoldWireInfo.ToolId => "GoldWireView",
                    var mode when GuangxunToolInfo.Supports(mode) => "GuangxunToolView",
                    _ => null
                };
                if (view == null)
                    return;
                CropLoadedGuangxunPreview();
                var parameters = new NavigationParameters();
                parameters.Add("RegionInfo", RegionInfo);
                parameters.Add("IRegionManager", _regionManager);
                parameters.Add("HalconWindowInfo", HalconWindowInfo);
                parameters.Add("RegionConfig", this);
                _regionManager.RequestNavigate("ModeRegion", view, parameters);
            }
            catch (Exception ex)
            {
                MessageBox.Show("切换模式时发生错误: " + ex.Message);
            }

        }

        void OnRegionInfoPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RegionInfo.ModeIndex))
                ModeChanged();
        }

        void UnsubscribeRegionInfo()
        {
            if (regionInfo != null)
                regionInfo.PropertyChanged -= OnRegionInfoPropertyChanged;
        }

        public override void OnDialogClosed()
        {
            try
            {
                _dialogClosed = true;
                PreviewReplaced?.Invoke();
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
                _loadedFullImage = false;
                UnsubscribeRegionInfo();
                _isRegionManagerUpDate = false;
                _suppressModeChanged = true;
                RegionInfo = parameters.GetValue<RegionInfo>("RegionInfo");
                RegionInfo.PropertyChanged += OnRegionInfoPropertyChanged;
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
