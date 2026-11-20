using HalconDotNet;
using Models.Structures;
using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;

namespace MyVision.RegionConfigViewModel
{
    public class FindModelModeViewModel : BindableBase, INavigationAware
    {
        readonly IDialogService _dialogService;
        bool suppressTemplateSelection;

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

        RegionConfigViewModel regionConfig;
        public RegionConfigViewModel RegionConfig
        {
            get => regionConfig;
            private set
            {
                if (regionConfig != null)
                {
                    regionConfig.PropertyChanged -= OnRegionConfigPropertyChanged;
                    regionConfig.PreviewReplaced -= ClearTestMatch;
                }
                SetProperty(ref regionConfig, value);
                if (regionConfig != null)
                {
                    regionConfig.PropertyChanged += OnRegionConfigPropertyChanged;
                    regionConfig.PreviewReplaced += ClearTestMatch;
                }
            }
        }

        (TemplateMatchResult Result, HObject Image, string WriteLog) lastTestMatch;
        private string lastResultText = "";
        public string LastResultText
        {
            get { return lastResultText; }
            set { SetProperty(ref lastResultText, value); }
        }

        public ObservableCollection<string> ProjectTemplateNames { get; } = new ObservableCollection<string>();

        private string selectedTemplateName = "";
        public string SelectedTemplateName
        {
            get { return selectedTemplateName; }
            set
            {
                if (!SetProperty(ref selectedTemplateName, value) || suppressTemplateSelection)
                    return;
                LoadSelectedTemplate(value);
            }
        }

        public IEnumerable<ModelClass> ModelClasses => Enum.GetValues(typeof(ModelClass)).Cast<ModelClass>();
        public IEnumerable<MatchChannel> MatchChannels => Enum.GetValues(typeof(MatchChannel)).Cast<MatchChannel>();

        public DelegateCommand MakeTemplateCmd { get; set; }
        public DelegateCommand EditTemplateCmd { get; set; }
        public DelegateCommand DeleteTemplateCmd { get; set; }
        public DelegateCommand TestMatchCmd { get; set; }
        public DelegateCommand AutoCalibrationCmd { get; }

        public FindModelModeViewModel(IDialogService dialogService)
        {
            _dialogService = dialogService;
            MakeTemplateCmd = new DelegateCommand(MakeTemplate);
            EditTemplateCmd = new DelegateCommand(EditTemplate);
            DeleteTemplateCmd = new DelegateCommand(DeleteTemplate);
            TestMatchCmd = new DelegateCommand(TestMatch);
            AutoCalibrationCmd = new DelegateCommand(() =>
            {
                try
                {
                    _dialogService.ShowDialog("AutoCalibrationView", new DialogParameters { { "RegionInfo", RegionInfo } }, _ =>
                    {
                        RegionConfig?.RefreshMachineCoordinates();
                        RefreshTestMatchCoordinates();
                    });
                }
                catch (Exception ex) { MessageBox.Show(ex.Message); }
            });
        }

        void RefreshProjectTemplates(string selectName = null)
        {
            suppressTemplateSelection = true;
            try
            {
                ProjectTemplateNames.Clear();
                foreach (var name in TemplateMatchingInfo.ListProjectTemplateNames())
                    ProjectTemplateNames.Add(name);

                var target = selectName ?? RegionInfo?.TemplateMatchingInfo?.ModelName;
                if (!string.IsNullOrWhiteSpace(target)
                    && !ProjectTemplateNames.Any(n => string.Equals(n, target, StringComparison.OrdinalIgnoreCase)))
                    ProjectTemplateNames.Insert(0, target);

                if (!string.IsNullOrWhiteSpace(target))
                {
                    var match = ProjectTemplateNames.FirstOrDefault(n =>
                        string.Equals(n, target, StringComparison.OrdinalIgnoreCase));
                    selectedTemplateName = match ?? "";
                }
                else
                {
                    selectedTemplateName = "";
                }
                RaisePropertyChanged(nameof(SelectedTemplateName));
            }
            finally
            {
                suppressTemplateSelection = false;
            }
        }

        void LoadSelectedTemplate(string name)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name) || RegionInfo?.TemplateMatchingInfo == null)
                    return;

                lastTestMatch = default;
                var info = RegionInfo.TemplateMatchingInfo;
                if (string.Equals(info.ModelName, name, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(info.ModelPath)
                    && File.Exists(TemplateMatchingInfo.ToFullPath(info.ModelPath)))
                {
                    LastResultText = $"当前模板：{info.ModelName}";
                    return;
                }

                var path = TemplateMatchingInfo.FindModelFile(name);
                if (string.IsNullOrWhiteSpace(path))
                {
                    LastResultText = $"未找到模板：{name}";
                    return;
                }

                if (info.LoadModel(path))
                    LastResultText = $"已加载模板：{info.ModelName}";
                else
                    MessageBox.Show("模板加载失败");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void MakeTemplate()
        {
            OpenTemplateDialog(false);
        }

        void EditTemplate()
        {
            OpenTemplateDialog(true);
        }

        void DeleteTemplate()
        {
            try
            {
                var name = SelectedTemplateName;
                if (string.IsNullOrWhiteSpace(name))
                    name = RegionInfo?.TemplateMatchingInfo?.ModelName;
                if (string.IsNullOrWhiteSpace(name))
                {
                    MessageBox.Show("请先选择要删除的模板");
                    return;
                }

                var confirm = MessageBox.Show($"确定删除模板「{name}」吗？", "确认",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.OK)
                    return;

                if (!TemplateMatchingInfo.DeleteProjectTemplate(name, out string error))
                {
                    MessageBox.Show(string.IsNullOrWhiteSpace(error) ? "未找到可删除的模板文件" : error);
                    return;
                }

                var info = RegionInfo.TemplateMatchingInfo;
                if (string.Equals(info.ModelName, name, StringComparison.OrdinalIgnoreCase))
                    info.ResetLoadedTemplate();

                RefreshProjectTemplates("");
                lastTestMatch = default;
                LastResultText = $"已删除模板：{name}";
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void OpenTemplateDialog(bool isEdit)
        {
            try
            {
                var info = RegionInfo.TemplateMatchingInfo;
                if (isEdit)
                {
                    if (string.IsNullOrWhiteSpace(SelectedTemplateName) && string.IsNullOrWhiteSpace(info.ModelName))
                    {
                        MessageBox.Show("请先选择要修改的模板");
                        return;
                    }
                    if (!string.IsNullOrWhiteSpace(SelectedTemplateName)
                        && !string.Equals(info.ModelName, SelectedTemplateName, StringComparison.OrdinalIgnoreCase))
                        LoadSelectedTemplate(SelectedTemplateName);
                    info.EnsureRegionLoaded(forceReload: true);
                }

                HObject imageCopy = null;
                var savedImg = info.GetSavedImageFullPath();
                if (isEdit)
                {
                    if (!string.IsNullOrWhiteSpace(savedImg))
                        HOperatorSet.ReadImage(out imageCopy, savedImg);
                    else if (HalconWindowInfo?.MyImage != null && HalconWindowInfo.MyImage.IsInitialized())
                        HOperatorSet.CopyImage(HalconWindowInfo.MyImage, out imageCopy);
                    else
                    {
                        MessageBox.Show("当前模板没有保存原图，且窗口未加载图片");
                        return;
                    }
                }
                else if (HalconWindowInfo?.MyImage != null && HalconWindowInfo.MyImage.IsInitialized())
                {
                    HOperatorSet.CopyImage(HalconWindowInfo.MyImage, out imageCopy);
                }
                else if (!string.IsNullOrWhiteSpace(savedImg))
                {
                    HOperatorSet.ReadImage(out imageCopy, savedImg);
                }
                else
                {
                    MessageBox.Show("未加载图片");
                    return;
                }

                var dialogParameters = new DialogParameters
                {
                    { "Image", imageCopy },
                    { "TemplateMatchingInfo", info },
                    { "IsEdit", isEdit }
                };
                _dialogService.ShowDialog("MakeTemplateView", dialogParameters, callback =>
                {
                    imageCopy.Dispose();
                    if (callback.Result == ButtonResult.OK)
                    {
                        lastTestMatch = default;
                        RefreshProjectTemplates(RegionInfo.TemplateMatchingInfo.ModelName);
                        LastResultText = $"当前模板：{RegionInfo.TemplateMatchingInfo.ModelName}";
                    }
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void TestMatch()
        {
            lastTestMatch = default;
            try
            {
                if (HalconWindowInfo?.MyImage == null || !HalconWindowInfo.MyImage.IsInitialized())
                {
                    MessageBox.Show("未加载图片");
                    return;
                }

                var info = RegionInfo.TemplateMatchingInfo;
                HObject search = RegionInfo.ApplyReduceOnCroppedImage(HalconWindowInfo.MyImage);
                TemplateMatchResult result = null;
                try
                {
                    result = info.Find(search);
                    DisplayTestMatch(result);
                    string writeLog = info.WriteMatchResultToModbus(result);
                    UpdateTestMatchText(result, writeLog);
                    if (info.IsLocateMode && result.IsFound)
                        lastTestMatch = (result, HalconWindowInfo.MyImage, writeLog);
                    if (!result.IsFound)
                        MessageBox.Show(result.Message);
                }
                finally
                {
                    search?.Dispose();
                    result?.DisposeDefects();
                }
            }
            catch (Exception ex)
            {
                try
                {
                    RegionInfo?.TemplateMatchingInfo?.WriteMatchResultToModbus(null, error: true);
                }
                catch { }
                MessageBox.Show(ex.Message);
            }
        }

        void DisplayTestMatch(TemplateMatchResult result)
        {
            var window = HalconWindowInfo.WindowControlWPF;
            if (window?.HalconWindow == null)
                return;

            window.HalconWindow.ClearWindow();
            window.HalconWindow.DispObj(HalconWindowInfo.MyImage);
            RegionInfo.TemplateMatchingInfo.Display(result, window,
                formatCoordinates: RegionConfig?.ShowMachineCoordinates == true ? RegionConfig.FormatMachineCoordinates : null);
        }

        void UpdateTestMatchText(TemplateMatchResult result, string writeLog)
        {
            string message = result.Message;
            if (result.IsFound && RegionConfig?.ShowMachineCoordinates == true)
            {
                string coordinates = RegionConfig.FormatMachineCoordinates(result.Row, result.Column);
                message = TemplateMatchResult.FormatCoordMessage(result.IsOk, result.Score, result.Column, result.Row,
                    result.Angle, coordinates);
            }
            LastResultText = string.IsNullOrWhiteSpace(writeLog) ? message : $"{message}  {writeLog}";
        }

        void RefreshTestMatchCoordinates()
        {
            var (result, image, writeLog) = lastTestMatch;
            if (result == null || !ReferenceEquals(image, HalconWindowInfo.MyImage))
                return;

            DisplayTestMatch(result);
            UpdateTestMatchText(result, writeLog);
        }

        void OnRegionConfigPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RegionConfigViewModel.ShowMachineCoordinates))
                RefreshTestMatchCoordinates();
        }

        void ClearTestMatch()
        {
            if (lastTestMatch.Result == null)
                return;
            lastTestMatch = default;
            LastResultText = "";
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            try
            {
                RegionInfo = navigationContext.Parameters.GetValue<RegionInfo>("RegionInfo");
                if (navigationContext.Parameters.ContainsKey("HalconWindowInfo"))
                    HalconWindowInfo = navigationContext.Parameters.GetValue<HalconWindowInfo>("HalconWindowInfo");
                lastTestMatch = default;
                RegionConfig = navigationContext.Parameters.GetValue<RegionConfigViewModel>("RegionConfig");
                HalconWindowInfo.SaveShapeModelCmd = MakeTemplateCmd;
                RefreshProjectTemplates(RegionInfo.TemplateMatchingInfo.ModelName);
                LastResultText = string.IsNullOrWhiteSpace(RegionInfo.TemplateMatchingInfo.ModelName)
                    ? "点击「制作模板」在弹窗中画区域"
                    : $"当前模板：{RegionInfo.TemplateMatchingInfo.ModelName}";
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;
        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            RegionConfig = null;
            lastTestMatch = default;
        }
    }
}
