using Microsoft.WindowsAPICodePack.Dialogs;
using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace MyVision.RegionConfigViewModel
{
    public class GetImageModeViewModel : BindableBase, INavigationAware
    {
        private RegionInfo regionInfo;

        public RegionInfo RegionInfo
        {
            get => regionInfo;
            private set => SetProperty(ref regionInfo, value);
        }

        public DelegateCommand SelectFolderCmd { get; }
        public DelegateCommand OpenFolderCmd { get; }

        public GetImageModeViewModel()
        {
            SelectFolderCmd = new DelegateCommand(SelectFolder);
            OpenFolderCmd = new DelegateCommand(OpenFolder);
        }

        private void SelectFolder()
        {
            try
            {
                using var dialog = new CommonOpenFileDialog { IsFolderPicker = true };
                if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
                    RegionInfo.SaveFilePath = dialog.FileName;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        private void OpenFolder()
        {
            try
            {
                if (!Directory.Exists(RegionInfo.SaveFilePath))
                {
                    MessageBox.Show("保存目录不存在，请先选择文件夹。");
                    return;
                }
                using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath(RegionInfo.SaveFilePath))
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            RegionInfo = navigationContext.Parameters.GetValue<RegionInfo>("RegionInfo");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;
        public void OnNavigatedFrom(NavigationContext navigationContext) { }
    }
}
