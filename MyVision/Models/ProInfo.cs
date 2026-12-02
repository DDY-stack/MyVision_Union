using Models.Structures;
using MyVision.Models.Structures;
using MyVision.Models.Tools;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MyVision.Models
{
    public class ProInfo:BindableBase
    {
        private ObservableCollection<LocalizationCellInfo> localizationCellInfos = new ObservableCollection<LocalizationCellInfo>();
        /// <summary>
        /// 检测单元集合
        /// </summary>
        public ObservableCollection<LocalizationCellInfo> LocalizationCellInfos
        {
            get { return localizationCellInfos; }
            set { SetProperty(ref localizationCellInfos, value); }
        }

        private HDevProgramInfo hDevProgramInfo = new HDevProgramInfo();
        /// <summary>
        /// 项目脚本
        /// </summary>
        public HDevProgramInfo HDevProgramInfo
        {
            get { return hDevProgramInfo; }
            set { SetProperty(ref hDevProgramInfo, value); }
        }

    }
}
