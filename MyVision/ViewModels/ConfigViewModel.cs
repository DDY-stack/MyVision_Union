using MyVision.Models;
using Prism.Commands;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Text;

namespace MyVision.ViewModels
{
    public class ConfigViewModel : BindableBase
    {
        public DelegateCommand SaveCmd { get; set; }
        public ConfigViewModel()
        {
            SaveCmd = new DelegateCommand(() =>
            {
                GlobalData.Instance.Save();
            });
        }
    }
}
