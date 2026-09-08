using MyVision.Models.Structures;
using MyVision.Models.Tools;
using MyVision.ViewModels;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

namespace MyVision.RegionConfigViewModel
{
    public class GrabEdgeModeViewModel : BaseDialogViewModel, INavigationAware
    {
        private IRegionManager _regionManager;
        private bool _isRegionManagerUpDate = false;
        private HalconWindowInfo? _halconWindowInfo;

        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get { return regionInfo; }
            set { SetProperty(ref regionInfo, value); }
        }

        private ObservableCollection<ProcessorOption> processors = new ObservableCollection<ProcessorOption>();
        public ObservableCollection<ProcessorOption> Processors
        {
            get { return processors; }
            set { SetProperty(ref processors, value); }
        }

        private ObservableCollection<int> threadsNum = new ObservableCollection<int>();
        public ObservableCollection<int> ThreadsNum
        {
            get { return threadsNum; }
            set { SetProperty(ref threadsNum, value); }
        }

        private int grabEdgeAlgorithmIndex;
        /// <summary>
        /// 抓边工具内的算法下标：0=ViTPose(AlgorithmIndex=3)，1=HRNet(AlgorithmIndex=4)。
        /// </summary>
        public int GrabEdgeAlgorithmIndex
        {
            get { return grabEdgeAlgorithmIndex; }
            set { SetProperty(ref grabEdgeAlgorithmIndex, value); }
        }

        static readonly Dictionary<int, int> GrabEdgeToAlgorithm = new()
        {
            { 0, 3 },
            { 1, 4 }
        };
        static readonly Dictionary<int, int> AlgorithmToGrabEdge = new()
        {
            { 3, 0 },
            { 4, 1 }
        };
        static readonly Dictionary<int, string> ModelViewsDic = new()
        {
            { 0, "VitPoseView" },
            { 1, "HrnetView" }
        };

        public DelegateCommand ReloadProcessorsCmd { get; set; }
        public DelegateCommand AlgorithmChangedCmd { get; set; }

        public GrabEdgeModeViewModel(IRegionManager regionManager, IDialogService dialogService)
        {
            _regionManager = regionManager.CreateRegionManager();
            Title = "AI抓边参数";
            ReloadProcessorsCmd = new DelegateCommand(ProcessorInit);
            AlgorithmChangedCmd = new DelegateCommand(() => NavigateAlgorithmView());
            ProcessorInit();
        }

        void ApplyGrabEdgeAlgorithm()
        {
            if (!GrabEdgeToAlgorithm.TryGetValue(GrabEdgeAlgorithmIndex, out int algorithmIndex))
                algorithmIndex = 3;
            RegionInfo.DeepLearningInfo.AlgorithmIndex = algorithmIndex;
        }

        void NavigateAlgorithmView(bool attachToDialogWindow = true)
        {
            ApplyGrabEdgeAlgorithm();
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
            string view = ModelViewsDic.TryGetValue(GrabEdgeAlgorithmIndex, out var name) ? name : "VitPoseView";
            _regionManager.RequestNavigate("AlgorithmRegion", view, parameters);
        }

        public void ProcessorInit()
        {
            int current = RegionInfo.DeepLearningInfo.Processor;
            ProcessorList.Fill(Processors);
            if (Processors.All(p => p.Value != current))
                RegionInfo.DeepLearningInfo.Processor = 0;
            else
                RegionInfo.DeepLearningInfo.Processor = current;
            ThreadsNum = new ObservableCollection<int>(Enumerable.Range(0, Environment.ProcessorCount + 1));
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

                RegionInfo.NormalizeMode();
                GrabEdgeAlgorithmIndex = AlgorithmToGrabEdge.TryGetValue(
                    RegionInfo.DeepLearningInfo.AlgorithmIndex, out int grabIndex)
                    ? grabIndex
                    : 0;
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
            _isRegionManagerUpDate = false;
        }
    }
}
