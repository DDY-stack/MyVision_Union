using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.IO;
using MyVision.Models;
using System.Windows;

namespace MyVision.ViewModels
{
    public class MainWindowViewModel : BindableBase
    {
        private string _title = "MyVision V1.0";
        public string Title
        {
            get { return _title; }
            set { SetProperty(ref _title, value); }
        }

        public IRegionManager regionManager { get; set; }
        public IDialogService dialogService { get; set; }

        private readonly DialogCacheService _dialogCacheService;
        public DelegateCommand EventLoadedCmd { get; set; }
        public DelegateCommand<string> SwitchCmd { get; set; }
        public DelegateCommand OpenScannerViewCmd { get; set; }
        public DelegateCommand OpenCameraWindowCmd { get; set; }
        public DelegateCommand<string> OpenDialogCmd { get; set; }

        public MainWindowViewModel(IRegionManager regionManager,
            IDialogService dialogService,
            DialogCacheService dialogCacheService)
        {
            this.regionManager = regionManager;
            this.dialogService = dialogService;
            this._dialogCacheService = dialogCacheService;

            EventLoadedCmd = new DelegateCommand(() =>
            {
                var dirPath = $"{AppDomain.CurrentDomain.BaseDirectory}Config";
                string[] directories = Directory.GetDirectories(dirPath);
                GlobalData.Instance.ProjectList.Clear();
                foreach (var item in directories)
                {
                    var name = Path.GetFileName(item);
                    GlobalData.Instance.ProjectList.Add(name);
                }
                //加载主界面
                this.regionManager.RequestNavigate("ContentRegion", "WorkView");
            });

            SwitchCmd = new DelegateCommand<string>((str) =>
            {
                regionManager.RequestNavigate("ContentRegion", str);
            });
            OpenDialogCmd = new DelegateCommand<string>(OpenDialog);
            OpenCameraWindowCmd = new DelegateCommand(() =>
            {
                _dialogCacheService.Show("CameraView", "hide");
            });
        }
        void OpenDialog(string ViewName)
        {
            try
            {
                dialogService.Show(ViewName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }
    }
}
