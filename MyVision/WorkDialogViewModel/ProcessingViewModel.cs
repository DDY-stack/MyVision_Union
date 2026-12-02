using HalconDotNet;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Mvvm;
using System;
using System.Windows;

namespace MyVision.WorkDialogViewModel
{
    public class ProcessingViewModel : BindableBase
    {
        private LocalizationCellInfo localizationCellInfo;
        public LocalizationCellInfo LocalizationCellInfo => localizationCellInfo;
        public bool HasCell => LocalizationCellInfo?.ProcessInfo != null;

        public DelegateCommand<string> SelectFolderCmd { get; }
        public DelegateCommand TestPositionCmd { get; }

        public ProcessingViewModel()
        {
            SelectFolderCmd = new DelegateCommand<string>(SelectFolder, _ => HasCell);
            TestPositionCmd = new DelegateCommand(TestPosition, () => HasCell);
        }

        public void SetCell(LocalizationCellInfo cell)
        {
            if (SetProperty(ref localizationCellInfo, cell, nameof(LocalizationCellInfo)))
            {
                RaisePropertyChanged(nameof(HasCell));
                SelectFolderCmd.RaiseCanExecuteChanged();
                TestPositionCmd.RaiseCanExecuteChanged();
            }
        }

        private void SelectFolder(string mode)
        {
            var process = LocalizationCellInfo?.ProcessInfo;
            if (process == null)
                return;

            try
            {
                using var dialog = new CommonOpenFileDialog { IsFolderPicker = true };
                if (dialog.ShowDialog() != CommonFileDialogResult.Ok)
                    return;

                switch (mode)
                {
                    case "image":
                        process.ImageSavePath = dialog.FileName;
                        break;
                    case "result":
                        process.ResultSavePath = dialog.FileName;
                        break;
                    case "ngpart":
                        process.NgImagePartSavePath = dialog.FileName;
                        break;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        private void TestPosition()
        {
            var cell = LocalizationCellInfo;
            if (cell?.ProcessInfo == null)
                return;

            HObject image = null;
            try
            {
                var dialog = new OpenFileDialog
                {
                    Title = "选择图片",
                    Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif|所有文件|*.*",
                    RestoreDirectory = true
                };
                if (dialog.ShowDialog() != true)
                    return;

                HOperatorSet.ReadImage(out image, dialog.FileName);
                cell.ProcessInfo.Position(ref image);
                cell.HalconWindowInfo.ShowImage(image);
                if (cell.ProcessInfo.IsCheckPositionSize && !cell.ProcessInfo.IsPositionSizeOk(image, out string message))
                    MessageBox.Show("定位裁剪尺寸超差：" + message);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
            finally
            {
                image?.Dispose();
            }
        }
    }
}
