using Prism.Mvvm;

namespace MyVision.Models.Structures
{
    public class ModbusTriggerItem : BindableBase
    {
        private string address = "0";
        /// <summary>
        /// Modbus 存储地址
        /// </summary>
        public string Address
        {
            get => address;
            set => SetProperty(ref address, string.IsNullOrWhiteSpace(value) ? "0" : value.Trim());
        }

        private int signal = 1;
        /// <summary>
        /// 触发信号，读到该值后触发并把地址归零
        /// </summary>
        public int Signal
        {
            get => signal;
            set => SetProperty(ref signal, value);
        }

        private string id = "";
        /// <summary>
        /// 图片 ID，触发后用该 ID 跑对应区域
        /// </summary>
        public string Id
        {
            get => id;
            set => SetProperty(ref id, value ?? "");
        }
    }
}
