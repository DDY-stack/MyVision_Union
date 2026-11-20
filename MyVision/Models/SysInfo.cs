using MyVision.Models.Personalized;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MyVision.Models
{
    public class SysInfo:BindableBase
    {
        private string backupFilePath = "";
        /// <summary>
        /// 备份地址
        /// </summary>
        public string BackupFilePath
        {
            get { return backupFilePath; }
            set { SetProperty(ref backupFilePath, value); }
        }

        private int windowColNums = 3;
        /// <summary>
        /// 窗口列数
        /// </summary>
        public int WindowColNums
        {
            get { return windowColNums; }
            set { SetProperty(ref windowColNums, value); }
        }

        private int windowResultSize = 50;
        /// <summary>
        /// 窗口结果大小
        /// </summary>
        public int WindowResultSize
        {
            get { return windowResultSize; }
            set { SetProperty(ref windowResultSize, value); }
        }

        private int labelsPosition = 0;
        /// <summary>
        /// 标签位置 0：左上 1：左下
        /// </summary>
        public int LabelsPosition
        {
            get { return labelsPosition; }
            set { SetProperty(ref labelsPosition, value); }
        }

        private int labelsSize = 14;
        /// <summary>
        /// 标签大小
        /// </summary>
        public int LabelsSize
        {
            get { return labelsSize; }
            set { SetProperty(ref labelsSize, value); }
        }

        private string foregroundColor = "#1A1A1A";
        /// <summary>
        /// 前景色（文字）
        /// </summary>
        public string ForegroundColor
        {
            get { return foregroundColor; }
            set { SetProperty(ref foregroundColor, value); }
        }

        private string backgroundColor = "#C4C4C4";
        /// <summary>
        /// 背景色
        /// </summary>
        public string BackgroundColor
        {
            get { return backgroundColor; }
            set { SetProperty(ref backgroundColor, value); }
        }

        private string fontColor = "#163A5F";
        /// <summary>
        /// 选中/强调色
        /// </summary>
        public string FontColor
        {
            get { return fontColor; }
            set { SetProperty(ref fontColor, value); }
        }

        private string controlColor = "#AFAFAF";
        /// <summary>
        /// 按钮、菜单等控件底色
        /// </summary>
        public string ControlColor
        {
            get { return controlColor; }
            set { SetProperty(ref controlColor, value); }
        }

        private string controlForeground = "#1A1A1A";
        /// <summary>
        /// 按钮、菜单等控件文字色
        /// </summary>
        public string ControlForeground
        {
            get { return controlForeground; }
            set { SetProperty(ref controlForeground, value); }
        }

        private string surfaceColor = "#B0B0B0";
        /// <summary>
        /// 略浅于背景的表面色（分组框等）
        /// </summary>
        public string SurfaceColor
        {
            get { return surfaceColor; }
            set { SetProperty(ref surfaceColor, value); }
        }

        private int themeIndex = 0;
        /// <summary>
        /// 主题 0：灰白 1：白色 2：深蓝 3：青
        /// </summary>
        public int ThemeIndex
        {
            get { return themeIndex; }
            set
            {
                if (SetProperty(ref themeIndex, value))
                    GlobalData.Instance?.ApplyTheme();
            }
        }

        private int resultWaitTimeoutSeconds = 120;
        /// <summary>
        /// style=70 等待推理结果的超时时间（秒）
        /// </summary>
        public int ResultWaitTimeoutSeconds
        {
            get { return resultWaitTimeoutSeconds; }
            set { SetProperty(ref resultWaitTimeoutSeconds, value); }
        }

        private string cameraType = "HikVision";
        /// <summary>
        /// 当前枚举用的相机品牌
        /// </summary>
        public string CameraType
        {
            get { return cameraType; }
            set { SetProperty(ref cameraType, string.IsNullOrWhiteSpace(value) ? "HikVision" : value); }
        }

        private string freeTcpListenIp = "0.0.0.0";
        public string FreeTcpListenIp
        {
            get => freeTcpListenIp;
            set => SetProperty(ref freeTcpListenIp, value ?? "0.0.0.0");
        }
        private int freeTcpPort = 8053;
        public int FreeTcpPort
        {
            get => freeTcpPort;
            set => SetProperty(ref freeTcpPort, value);
        }

        private bool isTcpLongConnection = false;
        /// <summary>
        /// TCP 长连接。false（默认）= 回完一包后关闭会话；true = 保持连接继续收下一包。
        /// 回退长连接：删此属性、配置勾选，以及 WorkViewModel/TcpServerHelper 中 IsTcpLongConnection 相关代码。
        /// </summary>
        public bool IsTcpLongConnection
        {
            get { return isTcpLongConnection; }
            set { SetProperty(ref isTcpLongConnection, value); }
        }

    }
}
