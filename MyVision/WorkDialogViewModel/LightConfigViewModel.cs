using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Commands;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MyVision.WorkDialogViewModel
{
    public class LightConfigViewModel : BaseDialogViewModel
    {
        LocalizationCellInfo localizationCellInfo { get; set; }

        private LightInfo lightInfo = new LightInfo();
        public LightInfo LightInfo
        {
            get { return lightInfo; }
            set { SetProperty(ref lightInfo, value); }
        }

        private ObservableCollection<string> portNames = new();
        public ObservableCollection<string> PortNames
        {
            get { return portNames; }
            set { SetProperty(ref portNames, value); }
        }
        public DelegateCommand SliderValueChangedCmd { get; set; }

        public LightConfigViewModel()
        {
            Title = "光源设置";
            SliderValueChangedCmd = new DelegateCommand(() =>
            {
                LightInfo.Send();
            });
        }

        public override void OnDialogClosed()
        {
            localizationCellInfo.LightInfo = LightInfo;
            GlobalData.Instance.Save();
        }

        public override void OnDialogOpened(IDialogParameters parameters)
        {
            localizationCellInfo = parameters.GetValue<LocalizationCellInfo>("LocalizationCellInfo");
            LightInfo = localizationCellInfo.LightInfo;
            lightInfo.init();
        }

    }
}
