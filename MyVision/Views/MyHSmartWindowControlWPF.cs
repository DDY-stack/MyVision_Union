using HalconDotNet;
using MyVision.Models.Structures;
using System.Windows;
using System.Windows.Threading;

namespace MyVision.Views
{
    public class MyHSmartWindowControlWPF : HSmartWindowControlWPF
    {
        bool _graphicsStackParamApplied;

        public MyHSmartWindowControlWPF() : base()
        {
            Loaded += OnControlLoaded;
        }

        void OnControlLoaded(object sender, RoutedEventArgs e)
        {
            QueueApplyGraphicsStackParam();
        }

        void QueueApplyGraphicsStackParam()
        {
            if (_graphicsStackParamApplied)
                return;

            Dispatcher.BeginInvoke(TryApplyGraphicsStackParam, DispatcherPriority.Loaded);
        }

        void TryApplyGraphicsStackParam()
        {
            if (_graphicsStackParamApplied)
                return;

            if (HalconWindow == null)
            {
                Dispatcher.BeginInvoke(TryApplyGraphicsStackParam, DispatcherPriority.Background);
                return;
            }

            HalconWindow.SetWindowParam("graphics_stack_max_element_num", 2000);
            _graphicsStackParamApplied = true;
        }

        // 重写 OnApplyTemplate
        public override void OnApplyTemplate()
        {
            if (DataContext is LocalizationCellInfo info)
            {
                //注意这里是子类给父类了
                info.HalconWindowInfo.WindowControlWPF = this; // <--- 把自己写入对应数据对象
            }
            else if (DataContext is RegionConfigViewModel.MakeTemplateViewModel makeVm)
            {
                makeVm.HalconWindowInfo.WindowControlWPF = this;
            }
            else if (DataContext is RegionConfigViewModel.RegionConfigViewModel viewmodel)
            {
                //注意这里是子类给父类了
                viewmodel.HalconWindowInfo.WindowControlWPF = this; // <--- 把自己写入对应数据对象
            }
        }
    }
}
