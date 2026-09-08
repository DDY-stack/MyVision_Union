using Microsoft.Win32;
using MyVision.Models;
using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using System;
using System.Linq;
using System.Windows;

namespace MyVision.RegionConfigViewModel
{
    public class ImageDiffModeViewModel : BindableBase, INavigationAware
    {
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

        public DelegateCommand LoadTemplateCmd { get; set; }

        public ImageDiffModeViewModel()
        {
            LoadTemplateCmd = new DelegateCommand(() =>
            {
                try
                {
                    var dialog = new OpenFileDialog
                    {
                        Filter = "图片|*.bmp;*.jpg;*.jpeg;*.png;*.tif;*.tiff|所有文件|*.*"
                    };
                    if (dialog.ShowDialog() != true)
                        return;
                    var cell = GlobalData.Instance.proInfo.LocalizationCellInfos
                        .FirstOrDefault(c => c.HalconWindowInfo?.Regions != null
                            && c.HalconWindowInfo.Regions.Contains(RegionInfo));
                    string cellName = cell?.CellName ?? "cell";
                    ProcessInfo processInfo = cell?.ProcessInfo;
                    RegionInfo.ImageDiffInfo.CopyAndLoadTemplate(dialog.FileName, cellName, RegionInfo.Index, processInfo);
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
                HalconWindowInfo = navigationContext.Parameters.GetValue<HalconWindowInfo>("HalconWindowInfo");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;
        public void OnNavigatedFrom(NavigationContext navigationContext) { }
    }
}
