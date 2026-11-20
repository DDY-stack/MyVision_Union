using MyLibrary0;
using MyVision.Models.CommunicationClasses;
using Prism.Mvvm;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;


namespace MyVision.Models
{
    public class GlobalData:BindableBase
    {
        /// <summary>
        /// 单例模式
        /// </summary>
        public static GlobalData Instance { private set; get; } = new GlobalData();

        private ProInfo _proInfo = new ProInfo();
        public ProInfo proInfo
        {
            get { return _proInfo; }
            set
            {
                if (ReferenceEquals(_proInfo, value))
                    return;
                if (_proInfo?.LocalizationCellInfos != null)
                {
                    foreach (var cell in _proInfo.LocalizationCellInfos)
                    {
                        if (cell?.HalconWindowInfo?.Regions == null)
                            continue;
                        foreach (var region in cell.HalconWindowInfo.Regions)
                            region?.ImageDiffInfo?.ClearCache();
                    }
                }
                SetProperty(ref _proInfo, value);
                LightService.ApplyProject(value);
            }
        }


        private SysInfo _sysInfo = new SysInfo();
        public SysInfo sysInfo
        {
            get { return _sysInfo; }
            set { SetProperty(ref _sysInfo, value); }
        }


        private string _ProjectSelected = "";
        /// <summary>
        /// 所选项目
        /// </summary>
        public string ProjectSelected
        {
            get { return _ProjectSelected; }
            set { SetProperty(ref _ProjectSelected, value); }
        }

        private ObservableCollection<string> _ProjectList = new();
        /// <summary>
        /// 项目列表
        /// </summary>
        public ObservableCollection<string> ProjectList
        {
            get { return _ProjectList; }
            set { SetProperty(ref _ProjectList, value); }
        }

        public List<string[]> ColorCombination=new List<string[]>();

        #region 个性化全局变量
        public TxTCPQueueManager queueManager = new TxTCPQueueManager();
        #endregion

        private GlobalData()
        {
            var b = JsonConfig.Read<SysInfo>("SysInfo");
            if (b == null)
            {
                sysInfo = new SysInfo();
            }
            else
            {
                sysInfo = b;
            }
            // 背景、文字、强调、控件底、控件字
            ColorCombination.Add(new string[] { "#C4C4C4", "#1A1A1A", "#163A5F", "#AFAFAF", "#1A1A1A" });//灰白
            ColorCombination.Add(new string[] { "#F0F0F0", "#1A1A1A", "#163A5F", "#E1E1E1", "#1A1A1A" });//白色
            ColorCombination.Add(new string[] { "#080736", "#FFFF00", "White", "#FFFF00", "#080736" });//深蓝
            ColorCombination.Add(new string[] { "#20C997", "#F8FAFC", "#00EFFF", "#F8FAFC", "#20C997" });//青
            ApplyTheme();
        }

        public void ApplyTheme()
        {
            if (sysInfo == null || ColorCombination.Count == 0)
                return;
            int i = sysInfo.ThemeIndex;
            if (i < 0 || i >= ColorCombination.Count)
                i = 0;
            var c = ColorCombination[i];
            sysInfo.BackgroundColor = c[0];
            sysInfo.ForegroundColor = c[1];
            sysInfo.FontColor = c[2];
            if (c.Length > 3)
                sysInfo.ControlColor = c[3];
            if (c.Length > 4)
                sysInfo.ControlForeground = c[4];
            sysInfo.SurfaceColor = LightenHex(c[0], 0.14);
        }

        static string LightenHex(string hex, double amount)
        {
            if (string.IsNullOrWhiteSpace(hex) || hex[0] != '#' || hex.Length < 7)
                return hex;
            byte r = Convert.ToByte(hex.Substring(1, 2), 16);
            byte g = Convert.ToByte(hex.Substring(3, 2), 16);
            byte b = Convert.ToByte(hex.Substring(5, 2), 16);
            r = (byte)Math.Clamp((int)(r + (255 - r) * amount), 0, 255);
            g = (byte)Math.Clamp((int)(g + (255 - g) * amount), 0, 255);
            b = (byte)Math.Clamp((int)(b + (255 - b) * amount), 0, 255);
            return $"#{r:X2}{g:X2}{b:X2}";
        }

        public bool LoadProject(string ProjectName)
        {
            try
            {
                MessageBoxResult result = MessageBoxResult.Yes;
                if (!SaveCheck())
                {
                    result = MessageBox.Show(
                        "是否保存项目",
                        "项目未保存",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Warning);
                    if (result == MessageBoxResult.Yes)
                    {
                        Save();
                    }
                    else if (result == MessageBoxResult.Cancel)
                    {
                        return false;
                    }
                }
                var a = JsonConfig.Read<ProInfo>($"{ProjectName}\\ProInfo");
                if (a == null)
                {
                    proInfo = new ProInfo();
                }
                else
                {
                    proInfo = a;
                }
                ProjectSelected = ProjectName;
                return true;
            }
            catch (Exception e)
            {
                MessageBox.Show("加载失败，" + e.Message);
                return false;
            }
        }

        public bool Save()
        {
            try
            {
                if (ProjectSelected != null && ProjectSelected != "")
                {
                    JsonConfig.Save<ProInfo>(proInfo, $"{ProjectSelected}\\ProInfo");
                }
                JsonConfig.Save<SysInfo>(sysInfo, "SysInfo");
                return true;
            }
            catch (Exception e)
            {
                MessageBox.Show("保存失败，" + e.Message);
                return false;
            }
        }

        public bool SaveCheck()
        {
            try
            {
                var OldObj = JsonConfig.Read<ProInfo>($"{ProjectSelected}\\ProInfo");
                if (OldObj == null)
                {
                    OldObj = new ProInfo();
                }
                string Old = JsonSerializer.Serialize(OldObj);
                string New = JsonSerializer.Serialize(proInfo);
                return Old == New;
            }
            catch (Exception e)
            {
                MessageBox.Show("，" + e.Message);
                return false;
            }
        }
    }
}
