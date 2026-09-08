using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MyVision.Views
{
    public partial class CellNameEditor : UserControl
    {
        bool _commitOnLostFocus = true;

        public CellNameEditor()
        {
            InitializeComponent();
        }

        void CellName_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (!CanEdit())
                return;

            if (DataContext is not LocalizationCellInfo cell)
                return;

            _commitOnLostFocus = true;
            NameEditBox.Text = cell.CellName ?? string.Empty;
            NameEditPopup.IsOpen = true;
            NameEditBox.Focus();
            NameEditBox.SelectAll();
            e.Handled = true;
        }

        void NameEditBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CommitNameEdit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CloseNameEditor();
                e.Handled = true;
            }
        }

        void NameEditBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_commitOnLostFocus && NameEditPopup.IsOpen)
                CommitNameEdit();
        }

        void CommitNameEdit()
        {
            if (DataContext is not LocalizationCellInfo cell)
            {
                CloseNameEditor();
                return;
            }

            var newName = NameEditBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(newName))
            {
                MessageBox.Show("窗口名称不能为空。");
                NameEditBox.Focus();
                return;
            }

            if (newName == cell.CellName)
            {
                CloseNameEditor();
                return;
            }

            bool isDuplicate = GlobalData.Instance.proInfo.LocalizationCellInfos
                .Any(x => x != cell && x.CellName == newName);
            if (isDuplicate)
            {
                MessageBox.Show("名称已存在，请重新输入！");
                NameEditBox.Focus();
                NameEditBox.SelectAll();
                return;
            }

            string oldName = cell.CellName;
            cell.CellName = newName;
            foreach (var other in GlobalData.Instance.proInfo.LocalizationCellInfos)
            {
                if (other.MirrorSourceName == oldName)
                    other.MirrorSourceName = newName;
            }
            CloseNameEditor();
        }

        void CloseNameEditor()
        {
            _commitOnLostFocus = false;
            NameEditPopup.IsOpen = false;
            _commitOnLostFocus = true;
        }

        bool CanEdit()
        {
            return FindWorkViewModel()?.IsChangeable ?? true;
        }

        WorkViewModel FindWorkViewModel()
        {
            DependencyObject parent = this;
            while (parent != null)
            {
                if (parent is FrameworkElement fe && fe.DataContext is WorkViewModel vm)
                    return vm;
                parent = VisualTreeHelper.GetParent(parent);
            }
            return null;
        }
    }
}
