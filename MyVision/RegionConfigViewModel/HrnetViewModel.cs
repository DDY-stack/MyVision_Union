using Microsoft.Win32;
using MyVision.Models.Structures;
using OnnxLibary;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using System;
using System.IO;
using System.Windows;

namespace MyVision.RegionConfigViewModel
{
    public class HrnetViewModel : BindableBase, INavigationAware
    {
        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get => regionInfo;
            set => SetProperty(ref regionInfo, value);
        }

        private HrnetCurveHeatmap? hrnet;
        public HrnetCurveHeatmap? Hrnet
        {
            get => hrnet;
            set => SetProperty(ref hrnet, value);
        }

        public DelegateCommand LoadModelCmd { get; }

        public HrnetViewModel()
        {
            LoadModelCmd = new DelegateCommand(() =>
            {
                try
                {
                    if (Hrnet == null)
                    {
                        MessageBox.Show("HRNet 模型未初始化。");
                        return;
                    }

                    OpenFileDialog of = new OpenFileDialog
                    {
                        Title = "选择模型",
                        Filter = "onnx Files (*.onnx)|*.onnx",
                        DefaultExt = ".onnx",
                        Multiselect = false,
                        RestoreDirectory = true
                    };
                    if (of.ShowDialog() == true)
                    {
                        Hrnet.IsEncryptedModel = RegionInfo.DeepLearningInfo.IsEncryptedModel;
                        if (Hrnet.LoadModel(of.FileName,
                            RegionInfo.DeepLearningInfo.Processor,
                            RegionInfo.DeepLearningInfo.IntraOpNumThreads))
                        {
                            RegionInfo.DeepLearningInfo.ModelPath = of.FileName;
                            RegionInfo.DeepLearningInfo.ModelName = Path.GetFileName(of.FileName);
                            RegionInfo.DeepLearningInfo.LabelInfoList.Clear();
                            RegionInfo.DeepLearningInfo.LabelInfoList.Add(new Models.Structures.LabelInfo("pose"));
                            RegionInfo.DeepLearningInfo.LabelInfoList[0].IsDraw = true;
                            MessageBox.Show("模型加载成功");
                        }
                        else
                        {
                            MessageBox.Show("模型加载失败");
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            try
            {
                RegionInfo = navigationContext.Parameters.GetValue<RegionInfo>("RegionInfo");
                EnsureHrnet();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void EnsureHrnet()
        {
            if (RegionInfo.DeepLearningInfo.OnnxModel is HrnetCurveHeatmap existing)
            {
                existing.IsEncryptedModel = RegionInfo.DeepLearningInfo.IsEncryptedModel;
                Hrnet = existing;
                return;
            }

            Hrnet = new HrnetCurveHeatmap
            {
                IsEncryptedModel = RegionInfo.DeepLearningInfo.IsEncryptedModel
            };
            RegionInfo.DeepLearningInfo.OnnxModel = Hrnet;
            if (!string.IsNullOrWhiteSpace(RegionInfo.DeepLearningInfo.ModelPath))
            {
                Hrnet.LoadModel(
                    RegionInfo.DeepLearningInfo.ModelPath,
                    RegionInfo.DeepLearningInfo.Processor,
                    RegionInfo.DeepLearningInfo.IntraOpNumThreads);
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;
        public void OnNavigatedFrom(NavigationContext navigationContext) { }
    }
}
