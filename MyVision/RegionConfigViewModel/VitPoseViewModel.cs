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
    public class VitPoseViewModel : BindableBase, INavigationAware
    {
        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get => regionInfo;
            set => SetProperty(ref regionInfo, value);
        }

        private VitPose? vitPose;
        public VitPose? VitPose
        {
            get => vitPose;
            set => SetProperty(ref vitPose, value);
        }

        public DelegateCommand LoadModelCmd { get; }

        public VitPoseViewModel()
        {
            LoadModelCmd = new DelegateCommand(() =>
            {
                try
                {
                    if (VitPose == null)
                    {
                        MessageBox.Show("ViTPose 模型未初始化。");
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
                        if (VitPose.LoadModel(of.FileName,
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
                EnsureVitPose();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void EnsureVitPose()
        {
            if (RegionInfo.DeepLearningInfo.OnnxModel is VitPose existing)
            {
                VitPose = existing;
                return;
            }

            VitPose = new VitPose();
            RegionInfo.DeepLearningInfo.OnnxModel = VitPose;
            if (!string.IsNullOrWhiteSpace(RegionInfo.DeepLearningInfo.ModelPath))
            {
                VitPose.LoadModel(
                    RegionInfo.DeepLearningInfo.ModelPath,
                    RegionInfo.DeepLearningInfo.Processor,
                    RegionInfo.DeepLearningInfo.IntraOpNumThreads);
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;
        public void OnNavigatedFrom(NavigationContext navigationContext) { }
    }
}
