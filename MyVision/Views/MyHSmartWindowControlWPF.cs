using HalconDotNet;
using MyVision.Models.Structures;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MyVision.Views
{
    public class MyHSmartWindowControlWPF : HSmartWindowControlWPF
    {
        public MyHSmartWindowControlWPF() : base() { }

        // 重写 OnApplyTemplate
        public override void OnApplyTemplate()
        {
            if (DataContext is LocalizationCellInfo info)
            {
                //注意这里是子类给父类了
                info.HalconWindowInfo.WindowControlWPF = this; // <--- 把自己写入对应数据对象
                this.HalconWindow.SetWindowParam("graphics_stack_max_element_num", new HTuple(500));
            }
        }
    }
}
