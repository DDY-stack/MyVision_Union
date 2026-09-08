using HalconDotNet;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Commands;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Windows;



namespace MyVision.WorkDialogViewModel
{
    public class ProcessingViewModel:BaseDialogViewModel
    {
        private LocalizationCellInfo localizationCellInfo = new LocalizationCellInfo();
        public LocalizationCellInfo LocalizationCellInfo
        {
            get { return localizationCellInfo; }
            set { SetProperty(ref localizationCellInfo, value); }
        }

        public DelegateCommand<string> SelectFolderCmd { get; set; }
        public DelegateCommand TestPositionCmd { get; set; }

        public ProcessingViewModel()
        {
            Title = "流程管理";
            SelectFolderCmd = new DelegateCommand<string>(SelectFolder);
            TestPositionCmd = new DelegateCommand(TestPosition);
        }


        public void SelectFolder(string mode)
        {
            try
            {
                try
                {
                    var dialog = new CommonOpenFileDialog();
                    dialog.IsFolderPicker = true;
                    if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
                    {
                        if (mode == "image")
                        {
                            LocalizationCellInfo.ProcessInfo.ImageSavePath = dialog.FileName;
                        }
                        else if (mode == "result")
                        {
                            LocalizationCellInfo.ProcessInfo.ResultSavePath = dialog.FileName;
                        }
                        else if (mode == "ngpart")
                        {
                            LocalizationCellInfo.ProcessInfo.NgImagePartSavePath = dialog.FileName;
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void TestPosition()
        {
            try
            {
                OpenFileDialog of = new OpenFileDialog
                {
                    //InitialDirectory = AppDomain.CurrentDomain.BaseDirectory + "SaveImages",
                    Title = "选择图片",
                    Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif|所有文件|*.*",
                    Multiselect = false,
                    RestoreDirectory = true
                };
                if (of.ShowDialog() == true)
                {
                    HOperatorSet.ReadImage(out HObject _Image, of.FileName);
                    LocalizationCellInfo.ProcessInfo.Position(ref _Image);
                    LocalizationCellInfo.HalconWindowInfo.ShowImage(_Image);
                    _Image.Dispose();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }



        public override void OnDialogClosed()
        {
            GlobalData.Instance.Save();
        }



        public override void OnDialogOpened(IDialogParameters parameters)
        {
            try
            {
                LocalizationCellInfo = parameters.GetValue<LocalizationCellInfo>("LocalizationCellInfo");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }
    }
}


