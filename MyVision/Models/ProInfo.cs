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

        private ObservableCollection<CameraInfo> needOpenedCameraList = new ObservableCollection<CameraInfo>();
        /// <summary>
        /// 默认开启的相机列表(用它替换CameraSerialNumber)
        /// </summary>
        public ObservableCollection<CameraInfo> NeedOpenedCameraList
        {
            get { return needOpenedCameraList; }
            set { SetProperty(ref needOpenedCameraList, value); }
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
