using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

namespace MyVision.WorkDialogView
{
    public class RegionModeNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string[] names = { "图片采集", "模型推理", "模板匹配", "脚本函数", "图像差分", "AI抓边" };
            return value is int index && index >= 0 && index < names.Length ? names[index] : "未设置";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>
    /// RegionManagerView.xaml 的交互逻辑
    /// </summary>
    public partial class RegionManagerView : UserControl
    {
        public RegionManagerView()
        {
            InitializeComponent();
        }

        private void RegionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.OriginalSource == RegionList && RegionList.SelectedItem != null)
                RegionList.Dispatcher.BeginInvoke(new Action(() => RegionList.ScrollIntoView(RegionList.SelectedItem)));
        }
    }
    public class ListToStringConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is IEnumerable<string> list)
            {
                if (list.Count() > 2)
                {
                    return string.Join(", ", list.Take(2)) + "...";
                }
                return string.Join(", ", list);
            }
            return string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
