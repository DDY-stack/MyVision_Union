using HalconDotNet;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using MyVision.Models;
using MyVision.Models.Observers;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Commands;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace MyVision.WorkDialogViewModel.WorkDialogViewModel
{
    public class PredictImageViewModel : BaseDialogViewModel
    {

        private LocalizationCellInfo localizationCellInfo = new LocalizationCellInfo();
        public LocalizationCellInfo LocalizationCellInfo
        {
            get { return localizationCellInfo; }
            set { SetProperty(ref localizationCellInfo, value); }
        }

        private string imagePath = "";
        public string ImagePath
        {
            get { return imagePath; }
            set { SetProperty(ref imagePath, value); }
        }

        private string folderPath = "";
        public string FolderPath
        {
            get { return folderPath; }
            set { SetProperty(ref folderPath, value); }
        }

        public DelegateCommand LoadImageCmd { get; set; }
        public DelegateCommand LoadFolderCmd { get; set; }
        public DelegateCommand PredictCmd { get; set; }

        private ImageInfo imageInfo = new ImageInfo();
        public HImage hImage = new HImage();
        public PredictImageViewModel()
        {
            Title = "选择图片";
            LoadImageCmd = new DelegateCommand(() =>
            {
                try
                {
                    OpenFileDialog of = new OpenFileDialog
                    {
                        Title = "选择图片",
                        Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif|所有文件|*.*",
                        Multiselect = false,
                        RestoreDirectory = true
                    };
                    if (of.ShowDialog() == true)
                    {
                        ImagePath = of.FileName;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
            LoadFolderCmd = new DelegateCommand(() =>
            {
                try
                {
                    var dialog = new CommonOpenFileDialog();
                    dialog.IsFolderPicker = true;
                    if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
                    {
                        FolderPath = dialog.FileName;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
            PredictCmd = new DelegateCommand(() =>
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(FolderPath))
                    {
                        if (!Directory.Exists(FolderPath))
                        {
                            MessageBox.Show("文件夹路径不存在");
                            return;
                        }
                        var files = LocalPredictHelper.GetImageFiles(FolderPath);
                        if (files.Count == 0)
                        {
                            MessageBox.Show("该文件夹中没有图片");
                            return;
                        }
                        if (!LocalPredictHelper.Run(LocalizationCellInfo, files[0], ref hImage))
                            return;
                        GlobalData.Instance.Save();
                        var parameters = new DialogParameters();
                        parameters.Add("LocalizationCellInfo", LocalizationCellInfo);
                        parameters.Add("ImageFiles", files);
                        parameters.Add("CurrentIndex", 0);
                        Save(parameters);
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(ImagePath))
                    {
                        MessageBox.Show("请选择图片或文件夹");
                        return;
                    }
                    if (!LocalPredictHelper.Run(LocalizationCellInfo, ImagePath, ref hImage))
                        return;
                    GlobalData.Instance.Save();
                    OnDialogClosed();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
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

    public static class LocalPredictHelper
    {
        static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff", ".gif" };

        public static List<string> GetImageFiles(string folder)
        {
            return Directory.GetFiles(folder)
                .Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public static bool Run(LocalizationCellInfo cell, string path, ref HImage hImage, string imageId = null)
        {
            try
            {
                hImage?.Dispose();
                hImage = new HImage(path);
            }
            catch
            {
                MessageBox.Show("图片加载失败,请检查路径是否正确");
                return false;
            }
            try
            {
                var imageInfo = new ImageInfo()
                {
                    Image = hImage,
                    imageSource = ImageSource.Local,
                    key = string.IsNullOrWhiteSpace(imageId) ? cell.ImageID : imageId
                };
                cell.Run(imageInfo);
                hImage.Dispose();
                cell.HalconWindowInfo.WindowControlWPF.HalconWindow.SetFont($"Arial-{GlobalData.Instance.sysInfo.LabelsSize}");
                cell.HalconWindowInfo.WindowControlWPF.HalconWindow.DispText(
                    new HTuple(path), "image", new HTuple(-10), new HTuple(0),
                    new HTuple(GlobalData.Instance.sysInfo.ForegroundColor),
                    new HTuple("box_color", "shadow"),
                    new HTuple(GlobalData.Instance.sysInfo.BackgroundColor, "false"));
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
                return false;
            }
        }
    }
}
