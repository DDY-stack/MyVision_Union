using Microsoft.Win32;
using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace MyVision.RegionConfigViewModel
{
    public class GoldWireViewModel : BindableBase, INavigationAware
    {
        readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        RegionInfo region;
        HalconWindowInfo windowInfo;
        RegionConfigViewModel config;
        GoldWireInspectionResult lastResult;
        int previewVersion;

        public GoldWireInfo Settings => region?.GoldWireInfo;
        public DelegateCommand<string> BrowseModelCmd { get; }
        public DelegateCommand TestCmd { get; }
        public DelegateCommand<string> SaveMaskCmd { get; }

        bool isIdle = true;
        public bool IsIdle
        {
            get => isIdle;
            private set => SetProperty(ref isIdle, value);
        }

        string status = "";
        public string Status
        {
            get => status;
            private set => SetProperty(ref status, value);
        }

        public GoldWireViewModel()
        {
            BrowseModelCmd = new DelegateCommand<string>(BrowseModel);
            TestCmd = new DelegateCommand(Test);
            SaveMaskCmd = new DelegateCommand<string>(SaveMask, _ => lastResult != null);
        }

        void BrowseModel(string stage)
        {
            if (Settings == null) return;
            bool segmentation = stage == "segmentation";
            var dialog = new OpenFileDialog
            {
                Title = segmentation ? "选择金线分割模型" : "选择金线随机森林模型",
                Filter = "ONNX 模型 (*.onnx)|*.onnx",
                RestoreDirectory = true
            };
            if (dialog.ShowDialog() != true) return;
            if (segmentation)
                Settings.SegmentationModelPath = dialog.FileName;
            else
                Settings.ForestModelPath = dialog.FileName;
        }

        async void Test()
        {
            if (!IsIdle || region == null) return;
            var source = windowInfo?.MyImage;
            if (source == null || !source.IsInitialized())
            {
                Status = "请先加载工作区域图像。";
                return;
            }

            ResetPreview();
            int version = previewVersion;
            var settings = Settings;
            GoldWireInspectionResult result = null;
            try
            {
                IsIdle = false;
                windowInfo.DisplayReduceRegions();
                Status = "正在检测金线…";
                using var input = region.GetGoldWirePreviewImage(source);
                var timer = Stopwatch.StartNew();
                result = await Task.Run(() => settings.Inspect(input));
                timer.Stop();
                // 后台试跑期间可能已更换图片、修改屏蔽区或关闭参数窗口。
                if (version != previewVersion)
                    return;
                if (!ReferenceEquals(source, windowInfo?.MyImage))
                {
                    ResetPreview();
                    return;
                }
                var window = windowInfo.WindowControlWPF?.HalconWindow;
                if (window != null)
                {
                    window.ClearWindow();
                    window.DispObj(source);
                    result.Display(window);
                }
                Status = $"上次试运行 {(result.IsOk ? "OK" : "NG")}　保留前景 {result.ComponentCount} 个，疑似 NG {result.NgCount} 个，耗时 {timer.ElapsedMilliseconds} ms。";
                lastResult = result;
                result = null;
                SaveMaskCmd.RaiseCanExecuteChanged();
            }
            catch (Exception ex)
            {
                if (version == previewVersion && ReferenceEquals(source, windowInfo?.MyImage))
                    Status = "金线检测失败：" + ex.Message;
            }
            finally
            {
                result?.Dispose();
                IsIdle = true;
            }
        }

        void SaveMask(string stage)
        {
            var result = lastResult;
            if (result == null) return;
            bool segmentation = stage == "segmentation";
            var dialog = new SaveFileDialog
            {
                Title = segmentation ? "导出二值分割掩码" : "导出三值分类掩码",
                FileName = segmentation ? "金线_分割掩码.png" : "金线_分类掩码.png",
                Filter = "PNG 图片 (*.png)|*.png",
                DefaultExt = ".png"
            };
            if (dialog.ShowDialog() != true || !ReferenceEquals(result, lastResult)) return;
            try
            {
                WriteMask(result, segmentation, dialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show("导出掩码失败：" + ex.Message);
            }
        }

        static void WriteMask(GoldWireInspectionResult result, bool segmentation, string path)
        {
            using var classes = segmentation ? null : result.CreateClassMask();
            var mask = classes ?? result.SegmentationMask;
            File.WriteAllBytes(path, mask.ImEncode(".png"));
        }

        void ResetPreview()
        {
            previewVersion++;
            Status = "";
            lastResult?.Dispose();
            lastResult = null;
            SaveMaskCmd.RaiseCanExecuteChanged();
        }

        void SettingsChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(GoldWireInfo.TileSize)) return;
            if (!dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(() => SettingsChanged(sender, e));
                return;
            }
            if (!ReferenceEquals(sender, Settings)) return;
            bool hadResult = lastResult != null;
            ResetPreview();
            if (hadResult) windowInfo?.DisplayReduceRegions();
            if (hadResult || !IsIdle) Status = "参数已修改，请重新试运行。";
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            if (config != null) config.PreviewReplaced -= ResetPreview;
            if (Settings != null) PropertyChangedEventManager.RemoveHandler(Settings, SettingsChanged, "");
            region = navigationContext.Parameters.GetValue<RegionInfo>("RegionInfo");
            PropertyChangedEventManager.AddHandler(Settings, SettingsChanged, "");
            windowInfo = navigationContext.Parameters.GetValue<HalconWindowInfo>("HalconWindowInfo");
            config = navigationContext.Parameters.GetValue<RegionConfigViewModel>("RegionConfig");
            if (config != null) config.PreviewReplaced += ResetPreview;
            RaisePropertyChanged(nameof(Settings));
            ResetPreview();
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            if (config != null) config.PreviewReplaced -= ResetPreview;
            if (Settings != null) PropertyChangedEventManager.RemoveHandler(Settings, SettingsChanged, "");
            windowInfo?.DisplayReduceRegions();
            ResetPreview();
            config = null;
            windowInfo = null;
            region = null;
        }
    }
}
