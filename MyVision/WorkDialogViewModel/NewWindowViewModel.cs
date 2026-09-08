using MyLibrary0;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Commands;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MyVision.WorkDialogViewModel
{
    public class NewWindowViewModel : BaseDialogViewModel
    {
        private bool _IsCopy = false;
        public bool IsCopy
        {
            get { return _IsCopy; }
            set
            {
                if (SetProperty(ref _IsCopy, value) && !value)
                    IsAddMirror = false;
            }
        }
        private bool _IsAddMirror = false;
        public bool IsAddMirror
        {
            get { return _IsAddMirror; }
            set
            {
                if (SetProperty(ref _IsAddMirror, value))
                {
                    RaisePropertyChanged(nameof(IsNameEnabled));
                    if (value)
                        SuggestMirrorName();
                }
            }
        }
        public bool IsNameEnabled => !IsAddMirror;
        private string _NewWindowName = "";
        public string NewWindowName
        {
            get { return _NewWindowName; }
            set { SetProperty(ref _NewWindowName, value); }
        }
        private LocalizationCellInfo _SelectedInfo = new();
        public LocalizationCellInfo SelectedInfo
        {
            get { return _SelectedInfo; }
            set
            {
                if (SetProperty(ref _SelectedInfo, value) && IsAddMirror)
                    SuggestMirrorName();
            }
        }

        void SuggestMirrorName()
        {
            if (SelectedInfo == null || string.IsNullOrWhiteSpace(SelectedInfo.CellName))
                return;
            string root = string.IsNullOrWhiteSpace(SelectedInfo.MirrorSourceName)
                ? SelectedInfo.CellName
                : SelectedInfo.MirrorSourceName;
            var names = GlobalData.Instance.proInfo.LocalizationCellInfos
                .Select(x => x.CellName)
                .ToHashSet();
            int n = 2;
            string name;
            do
            {
                name = $"{root}_{n}";
                n++;
            }
            while (names.Contains(name));
            NewWindowName = name;
        }

        public DelegateCommand CreateWindowCmd { get; set; }

        public NewWindowViewModel()
        {
            Title = "添加窗口";
            CreateWindowCmd = new DelegateCommand(() =>
            {
                bool isDuplicate = GlobalData.Instance.proInfo.LocalizationCellInfos.Any(x => x.CellName == NewWindowName);
                if (isDuplicate)
                {
                    System.Windows.MessageBox.Show("名称已存在，请重新输入！");
                    return;
                }
                if (IsCopy)
                {
                    LocalizationCellInfo localizationCellInfo = DeepCopy.DeepCopyByJson(SelectedInfo);
                    if (localizationCellInfo == null)
                    {
                        localizationCellInfo = new LocalizationCellInfo();
                    }
                    localizationCellInfo.CellName = NewWindowName;
                    if (IsAddMirror && SelectedInfo != null && !string.IsNullOrWhiteSpace(SelectedInfo.CellName))
                    {
                        localizationCellInfo.MirrorSourceName = string.IsNullOrWhiteSpace(SelectedInfo.MirrorSourceName)
                            ? SelectedInfo.CellName
                            : SelectedInfo.MirrorSourceName;
                    }
                    else
                    {
                        localizationCellInfo.MirrorSourceName = "";
                    }
                    GlobalData.Instance.proInfo.LocalizationCellInfos.Add(localizationCellInfo);
                }
                else
                {
                    GlobalData.Instance.proInfo.LocalizationCellInfos.Add(new(NewWindowName));
                }
                OnDialogClosed();
            });
        }
    }
}
