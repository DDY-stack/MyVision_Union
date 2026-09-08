using Microsoft.Win32;
using MyVision.Models.Structures;
using OnnxLibary;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using System;
using System.IO;
using System.Windows;
using UnsupervisedModel;

namespace MyVision.RegionConfigViewModel
{
    public class EfficientADViewModel : BindableBase, INavigationAware
    {
        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get => regionInfo;
            set => SetProperty(ref regionInfo, value);
        }

        private EfficientAD? efficientAD;
        public EfficientAD? EfficientAD
        {
            get => efficientAD;
            set => SetProperty(ref efficientAD, value);
        }

        private HalconWindowInfo? halconWindowInfo;
        public HalconWindowInfo? HalconWindowInfo
        {
            get => halconWindowInfo;
            set => SetProperty(ref halconWindowInfo, value);
        }

        public DelegateCommand LoadModelCmd { get; }
        public DelegateCommand AddScoreRoiCmd { get; }
        public DelegateCommand<AnomalyThresholdRoi> EditScoreRoiRegionCmd { get; }
        public DelegateCommand<AnomalyThresholdRoi> SaveScoreRoiRegionCmd { get; }
        public DelegateCommand<AnomalyThresholdRoi> RemoveScoreRoiCmd { get; }

        public EfficientADViewModel()
        {
            LoadModelCmd = new DelegateCommand(() =>
            {
                try
                {
                    if (EfficientAD == null)
                    {
                        MessageBox.Show("EfficientAD 模型未初始化。");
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
                        if (EfficientAD.LoadModel(of.FileName,
                            RegionInfo.DeepLearningInfo.Processor,
                            RegionInfo.DeepLearningInfo.IntraOpNumThreads))
                        {
                            RegionInfo.DeepLearningInfo.ModelPath = of.FileName;
                            RegionInfo.DeepLearningInfo.ModelName = Path.GetFileName(of.FileName);
                            RegionInfo.DeepLearningInfo.LabelInfoList.Clear();
                            RegionInfo.DeepLearningInfo.LabelInfoList.Add(new Models.Structures.LabelInfo("NG"));
                            RegionInfo.DeepLearningInfo.LabelInfoList[0].IsDraw = true;
                            RegionInfo.DeepLearningInfo.LabelInfoList[0].IsSegAreaThreshold = true;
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

            AddScoreRoiCmd = new DelegateCommand(() =>
            {
                if (EfficientAD == null) return;
                int n = EfficientAD.ScoreRois.Count + 1;
                EfficientAD.ScoreRois.Add(new AnomalyThresholdRoi
                {
                    Name = $"ROI{n}",
                    AnomalyScore = EfficientAD.AnomalyScore,
                });
            });

            EditScoreRoiRegionCmd = new DelegateCommand<AnomalyThresholdRoi>(roi =>
            {
                try
                {
                    if (roi == null) return;
                    if (HalconWindowInfo == null)
                    {
                        MessageBox.Show("未绑定 Halcon 窗口，请在区域参数界面中操作。");
                        return;
                    }
                    if (!roi.HasRegion || roi.Row1 == roi.Row2 || roi.Col1 == roi.Col2)
                    {
                        MessageBox.Show("该分区尚未保存区域，请先绘制矩形后点击保存。");
                        return;
                    }

                    HalconWindowInfo.ShowRectangle1AsRoi(roi.Row1, roi.Col1, roi.Row2, roi.Col2);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });

            SaveScoreRoiRegionCmd = new DelegateCommand<AnomalyThresholdRoi>(roi =>
            {
                try
                {
                    if (roi == null) return;
                    if (HalconWindowInfo == null)
                    {
                        MessageBox.Show("未绑定 Halcon 窗口，请在区域参数界面中操作。");
                        return;
                    }

                    if (!HalconWindowInfo.TryReadNonReduceRectangle1(out double row1, out double col1, out double row2, out double col2))
                    {
                        MessageBox.Show("请先在左侧窗口绘制矩形ROI（右键 → 绘制ROI → 绘制矩形），并选中要保存的矩形。");
                        return;
                    }

                    roi.Row1 = row1;
                    roi.Col1 = col1;
                    roi.Row2 = row2;
                    roi.Col2 = col2;
                    roi.HasRegion = true;
                    HalconWindowInfo.ClearAllRoi();
                    MessageBox.Show("区域保存成功");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });

            RemoveScoreRoiCmd = new DelegateCommand<AnomalyThresholdRoi>(roi =>
            {
                if (EfficientAD == null || roi == null) return;
                EfficientAD.ScoreRois.Remove(roi);
            });
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            try
            {
                RegionInfo = navigationContext.Parameters.GetValue<RegionInfo>("RegionInfo");
                if (navigationContext.Parameters.ContainsKey("HalconWindowInfo"))
                    HalconWindowInfo = navigationContext.Parameters.GetValue<HalconWindowInfo>("HalconWindowInfo");
                EnsureEfficientAD();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void EnsureEfficientAD()
        {
            if (RegionInfo.DeepLearningInfo.OnnxModel is EfficientAD existing)
            {
                EfficientAD = existing;
                EfficientAD.ScoreRois ??= new System.Collections.ObjectModel.ObservableCollection<AnomalyThresholdRoi>();
                return;
            }

            EfficientAD = new EfficientAD();
            RegionInfo.DeepLearningInfo.OnnxModel = EfficientAD;
            if (!string.IsNullOrWhiteSpace(RegionInfo.DeepLearningInfo.ModelPath))
            {
                EfficientAD.LoadModel(
                    RegionInfo.DeepLearningInfo.ModelPath,
                    RegionInfo.DeepLearningInfo.Processor,
                    RegionInfo.DeepLearningInfo.IntraOpNumThreads);
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;
        public void OnNavigatedFrom(NavigationContext navigationContext) { }
    }
}
