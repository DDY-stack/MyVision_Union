using System;
using System.Collections.Generic;
using HalconDotNet;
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

namespace MyVision.RegionConfigView
{
    /// <summary>
    /// RegionConfigView.xaml 的交互逻辑
    /// </summary>
    public partial class RegionConfigView : UserControl
    {
        public RegionConfigView()
        {
            InitializeComponent();
        }

        private void OnHalconMouseMove(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            if (DataContext is RegionConfigViewModel.RegionConfigViewModel viewModel)
                viewModel.UpdatePreviewPointer(e.Row, e.Column);
        }
    }
}
