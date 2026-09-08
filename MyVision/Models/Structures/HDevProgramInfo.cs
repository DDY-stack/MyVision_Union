using HalconDotNet;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json.Serialization;
using System.Windows;

namespace Models.Structures
{
    public class HDevProgramInfo:BindableBase
    {
        private string positionScriptPath = "";
        /// <summary>
        /// 图像脚本路径
        /// </summary
        public string PositionScriptPath
        {
            get { return positionScriptPath; }
            set { SetProperty(ref positionScriptPath, value); }
        }

        private ObservableCollection<string> procedureNames = new ObservableCollection<string>();
        /// <summary>
        /// 脚本中函数名称集合
        /// </summary>
        public ObservableCollection<string> ProcedureNames
        {
            get { return procedureNames; }
            set { SetProperty(ref procedureNames, value); }
        }

        [JsonIgnore]
        public HDevProgram Program;

        public HDevProgramInfo() { }
        public void Load(string hdevPath)
        {
            Program = new(hdevPath);
            PositionScriptPath = hdevPath;
            Application.Current.Dispatcher.Invoke(() =>
            {
                ProcedureNames.Clear();
                ProcedureNames.AddRange(Program.GetLocalProcedureNames().SArr);
            });
        }
    }
}
