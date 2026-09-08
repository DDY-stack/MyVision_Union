using HalconDotNet;
using Microsoft.WindowsAPICodePack.Dialogs;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using MyVision.WorkDialogViewModel.WorkDialogViewModel;
using Prism.Commands;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;

namespace MyVision.WorkDialogViewModel
{
    public class PredictFolderViewModel : BaseDialogViewModel
    {
        private LocalizationCellInfo localizationCellInfo = new LocalizationCellInfo();
        public LocalizationCellInfo LocalizationCellInfo
        {
            get { return localizationCellInfo; }
            set { SetProperty(ref localizationCellInfo, value); }
        }

        private string folder1Path = "";
        public string Folder1Path
        {
            get { return folder1Path; }
            set { SetProperty(ref folder1Path, value); }
        }

        private string folder2Path = "";
        public string Folder2Path
        {
            get { return folder2Path; }
            set { SetProperty(ref folder2Path, value); }
        }

        private string currentImageText = "";
        public string CurrentImageText
        {
            get { return currentImageText; }
            set { SetProperty(ref currentImageText, value); }
        }

        private string testImageId = "";
        /// <summary>
        /// 文件夹测试用的图片 id，可随时改，不影响窗口上保存的 ImageID。
        /// </summary>
        public string TestImageId
        {
            get { return testImageId; }
            set { SetProperty(ref testImageId, value); }
        }

        public DelegateCommand PrevCmd { get; }
        public DelegateCommand NextCmd { get; }
        public DelegateCommand SaveToFolder1Cmd { get; }
        public DelegateCommand SaveToFolder2Cmd { get; }
        public DelegateCommand<string> SelectFolderCmd { get; }

        List<string> imageFiles = new List<string>();
        int currentIndex = 0;
        HImage hImage = new HImage();

        public PredictFolderViewModel()
        {
            Title = "文件夹推理";
            PrevCmd = new DelegateCommand(Prev);
            NextCmd = new DelegateCommand(Next);
            SaveToFolder1Cmd = new DelegateCommand(() => SaveOriginal(Folder1Path, "文件夹1"));
            SaveToFolder2Cmd = new DelegateCommand(() => SaveOriginal(Folder2Path, "文件夹2"));
            SelectFolderCmd = new DelegateCommand<string>(SelectFolder);
        }

        public override void OnDialogClosed()
        {
            hImage?.Dispose();
        }

        public override void OnDialogOpened(IDialogParameters parameters)
        {
            try
            {
                LocalizationCellInfo = parameters.GetValue<LocalizationCellInfo>("LocalizationCellInfo");
                imageFiles = parameters.GetValue<List<string>>("ImageFiles") ?? new List<string>();
                currentIndex = parameters.GetValue<int>("CurrentIndex");
                if (string.IsNullOrWhiteSpace(TestImageId))
                    TestImageId = LocalizationCellInfo?.ImageID ?? "";
                RefreshCurrentText();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void Prev()
        {
            if (imageFiles.Count == 0)
                return;
            if (currentIndex <= 0)
            {
                MessageBox.Show("已经是第一张");
                return;
            }
            PredictAt(currentIndex - 1);
        }

        void Next()
        {
            if (imageFiles.Count == 0)
                return;
            if (currentIndex >= imageFiles.Count - 1)
            {
                MessageBox.Show("已经是最后一张");
                return;
            }
            PredictAt(currentIndex + 1);
        }

        void PredictAt(int index)
        {
            try
            {
                if (!LocalPredictHelper.Run(LocalizationCellInfo, imageFiles[index], ref hImage, TestImageId))
                    return;
                currentIndex = index;
                RefreshCurrentText();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void SaveOriginal(string destFolder, string folderName)
        {
            try
            {
                if (imageFiles.Count == 0 || currentIndex < 0 || currentIndex >= imageFiles.Count)
                {
                    MessageBox.Show("当前没有可保存的图片");
                    return;
                }
                if (string.IsNullOrWhiteSpace(destFolder))
                {
                    MessageBox.Show($"请先选择{folderName}路径");
                    return;
                }
                Directory.CreateDirectory(destFolder);
                string source = imageFiles[currentIndex];
                string dest = Path.Combine(destFolder, Path.GetFileName(source));
                File.Copy(source, dest, true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void SelectFolder(string mode)
        {
            try
            {
                var dialog = new CommonOpenFileDialog();
                dialog.IsFolderPicker = true;
                if (dialog.ShowDialog() == CommonFileDialogResult.Ok)
                {
                    if (mode == "1")
                        Folder1Path = dialog.FileName;
                    else if (mode == "2")
                        Folder2Path = dialog.FileName;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void RefreshCurrentText()
        {
            if (imageFiles.Count == 0)
            {
                CurrentImageText = "当前没有图片";
                return;
            }
            CurrentImageText = $"{Path.GetFileName(imageFiles[currentIndex])}  ({currentIndex + 1}/{imageFiles.Count})";
        }
    }
}
