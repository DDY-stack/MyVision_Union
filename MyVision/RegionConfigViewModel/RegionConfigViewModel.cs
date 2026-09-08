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

        Dictionary<int, string> ViewDic = new Dictionary<int, string>();

        public bool _isRegionManagerUpDate = false;
        private bool _suppressModeChanged;

        public DelegateCommand ModeChangedCmd { get; set; }
        public DelegateCommand DrawReduceRegionCmd { get; set; }
        public DelegateCommand ClearReduceRegionCmd { get; set; }
        public DelegateCommand PersonalizationCmd { get; set; }

        public RegionConfigViewModel(IRegionManager regionManager, IDialogService dialogService)
        {
            _regionManager = regionManager.CreateRegionManager();
            _dialogService = dialogService;
            Title = "区域参数";
            Task.Run(async () =>
            {
                while (HalconWindowInfo.WindowControlWPF == null)
                {
                    await Task.Delay(100);
                }
                while (HalconWindowInfo.WindowControlWPF.HalconWindow == null)
                {
                    await Task.Delay(100);
                }
                HalconWindowInfo.WindowControlWPF.HalconWindow.DispObj(HalconWindowInfo.MyImage);
                halconWindowInfo.WindowControlWPF.SetFullImagePart();
            });
            CreateDic();
            ModeChangedCmd = new DelegateCommand(ModeChanged);
            DrawReduceRegionCmd = new DelegateCommand(() =>
            {
                try
                {
                    if (HalconWindowInfo.ReduceRoiList.Count == 0)
                    {
                        MessageBox.Show("当前无屏蔽区域");
                        return;
                    }
                    var region = RegionInfo.UnionRegion(HalconWindowInfo.ReduceRoiList);
                    HalconWindowInfo.WindowControlWPF.HalconWindow.SetColor("blue");
                    HalconWindowInfo.WindowControlWPF.HalconWindow.SetDraw("margin");
                    HalconWindowInfo.WindowControlWPF.HalconWindow.SetLineStyle(new HTuple(10, 5));
                    HalconWindowInfo.WindowControlWPF.HalconWindow.DispObj(region);
                    region.Dispose();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
            ClearReduceRegionCmd = new DelegateCommand(() =>
            {
                HalconWindowInfo.ReduceRoiList.Clear();
                RegionInfo.ReduceRois.Clear();
            });
            PersonalizationCmd = new DelegateCommand(() =>
            {
                try
                {
                    DialogParameters dialogParameters = new DialogParameters();
                    dialogParameters.Add("RegionInfo", RegionInfo);
                    dialogService.Show("PersonalizationView", dialogParameters, callback => { });

                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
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
                UnsubscribeRegionInfo();
                _isRegionManagerUpDate = false;
                RegionInfo.ReduceRois.Clear();
                RegionInfo.ReduceRois.AddRange(HalconWindowInfo.ReduceRoiList);
                RegionInfo.ImageId = IndexStr.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                                        .Select(item => item.Trim())
                                        .ToList()
                                        .Distinct().ToList();
                LocalizationCellInfo.SyncMirrorRegionImageIds(RegionInfo);
                GlobalData.Instance.Save();
                HalconWindowInfo.MyImage.Dispose();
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
                UnsubscribeRegionInfo();
                _isRegionManagerUpDate = false;
                _suppressModeChanged = true;
                RegionInfo = parameters.GetValue<RegionInfo>("RegionInfo");
                RegionInfo.NormalizeMode();
                RegionInfo.PropertyChanged += OnRegionInfoPropertyChanged;
                HalconWindowInfo.MyImage = parameters.GetValue<HObject>("Image");
                if (HalconWindowInfo.MyImage != null && HalconWindowInfo.MyImage.IsInitialized())
                    HOperatorSet.GetImageSize(HalconWindowInfo.MyImage, out HalconWindowInfo.MyImageWidth, out HalconWindowInfo.MyImageHeight);
                HalconWindowInfo.ReduceRoiList=RegionInfo.ReduceRois.ToList();
                IndexStr = string.Join("，", RegionInfo.ImageId);
                _suppressModeChanged = false;
                ModeChanged();
            }
            catch(Exception ex)
            {
                _suppressModeChanged = false;
                MessageBox.Show("打开窗口时发生错误: " + ex.Message);
            }
        }
    }
}
