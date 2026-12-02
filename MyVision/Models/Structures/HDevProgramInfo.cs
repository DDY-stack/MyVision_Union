using HalconDotNet;
using Prism.Mvvm;
using System.Collections.ObjectModel;
using System.Linq;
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
            var program = new HDevProgram(hdevPath);
            using var localProcedures = program.GetLocalProcedureNames();
            var names = localProcedures.SArr;
            Application.Current.Dispatcher.Invoke(() =>
            {
                Program = program;
                PositionScriptPath = hdevPath;
                if (ProcedureNames == null || !ProcedureNames.SequenceEqual(names))
                    ProcedureNames = new ObservableCollection<string>(names);
            });
        }
    }
}
