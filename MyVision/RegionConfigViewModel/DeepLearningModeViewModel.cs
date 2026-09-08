using DryIoc;
using HalconDotNet;
using Microsoft.Win32;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.Models.Tools;
using MyVision.RegionConfigView;
using MyVision.ViewModels;
using OnnxLibary.Yolo;
using OpenCvSharp.Flann;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace MyVision.RegionConfigViewModel
{
    public class DeepLearningModeViewModel : BaseDialogViewModel, INavigationAware
    {
        private IRegionManager _regionManager;
        public event Action<IDialogResult> RequestClose;
        private bool _isRegionManagerUpDate = false;
        private HalconWindowInfo? _halconWindowInfo;

        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get { return regionInfo; }
            set { SetProperty(ref regionInfo, value); }
        }

        private ObservableCollection<ProcessorOption> processors = new ObservableCollection<ProcessorOption>();
        /// <summary>
        /// 处理器集合（CPU 和 DXGI/DirectML 显卡，Value=设备号+1）
        /// </summary>
        public ObservableCollection<ProcessorOption> Processors
        {
            get { return processors; }
            set { SetProperty(ref processors, value); }
        }

        private ObservableCollection<int> threadsNum = new ObservableCollection<int>();
        /// <summary>
        /// 线程数集合
        /// </summary>
        public ObservableCollection<int> ThreadsNum
        {
            get { return threadsNum; }
            set { SetProperty(ref threadsNum, value); }
        }
        Dictionary<int,string> ModelViewsDic=new Dictionary<int,string>();

        public DelegateCommand ReloadProcessorsCmd { get; set; }
        public DelegateCommand AlgorithmChangedCmd { get; set; }

        public DeepLearningModeViewModel(IRegionManager regionManager, IDialogService dialogService)
        {
            _regionManager = regionManager.CreateRegionManager();
            ModelViewsDic.Add(0, "YoloView");
            ModelViewsDic.Add(1, "PatchCoreView");
            ModelViewsDic.Add(2, "EfficientADView");
            Title = "模型参数";
            ReloadProcessorsCmd = new DelegateCommand(ProcessorInit);
            AlgorithmChangedCmd = new DelegateCommand(() => NavigateAlgorithmView());
            ProcessorInit();
        }

        void NavigateAlgorithmView(bool attachToDialogWindow = true)
        {
            if (attachToDialogWindow && !_isRegionManagerUpDate)
            {
                var window = Application.Current.Windows
                    .OfType<DialogWindow>()
                    .FirstOrDefault(w => ReferenceEquals(w.DataContext, this));
                if (window != null)
                {
                    RegionManager.SetRegionManager(window, _regionManager);
                    RegionManager.UpdateRegions();
                    _isRegionManagerUpDate = true;
                }
            }

            var parameters = new NavigationParameters();
            parameters.Add("RegionInfo", RegionInfo);
            if (_halconWindowInfo != null)
                parameters.Add("HalconWindowInfo", _halconWindowInfo);
            int algorithmIndex = RegionInfo.DeepLearningInfo.AlgorithmIndex;
            if (!ModelViewsDic.ContainsKey(algorithmIndex))
                algorithmIndex = 0;
            _regionManager.RequestNavigate(
                "AlgorithmRegion",
                ModelViewsDic[algorithmIndex],
                parameters);
        }

        public void ProcessorInit()
        {
            int current = RegionInfo.DeepLearningInfo.Processor;
            ProcessorList.Fill(Processors);
            if (Processors.All(p => p.Value != current))
                RegionInfo.DeepLearningInfo.Processor = 0;
            else
                RegionInfo.DeepLearningInfo.Processor = current;
            ThreadsNum = new ObservableCollection<int>(Enumerable.Range(0, Environment.ProcessorCount+1));
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            try
            {
                RegionInfo = navigationContext.Parameters.GetValue<RegionInfo>("RegionInfo");
                if (navigationContext.Parameters.ContainsKey("IRegionManager"))
                    _regionManager = navigationContext.Parameters.GetValue<IRegionManager>("IRegionManager");
                if (navigationContext.Parameters.ContainsKey("HalconWindowInfo"))
                    _halconWindowInfo = navigationContext.Parameters.GetValue<HalconWindowInfo>("HalconWindowInfo");

                NavigateAlgorithmView(attachToDialogWindow: false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;
        public void OnNavigatedFrom(NavigationContext navigationContext) { }
        public override void OnDialogClosed()
        {
            try
            {
                _isRegionManagerUpDate = false;
            }
            catch (Exception ex)
            {
                MessageBox.Show("关闭窗口时发生错误: " + ex.Message);
            }
        }

        public override void OnDialogOpened(IDialogParameters parameters)
        {
            try
            {
                _isRegionManagerUpDate = false;
                RegionInfo = new RegionInfo();
                RegionInfo.DeepLearningInfo = parameters.GetValue<DeepLearningInfo>("DeepLearningInfo");
                RegionInfo.Init();
                NavigateAlgorithmView();
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开窗口时发生错误: " + ex.Message);
            }
        }
    }
}
