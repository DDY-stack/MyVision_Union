using Prism.Mvvm;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace MyVision.Models.Personalized
{
    public class PersonalizedConfig : BindableBase, IJsonOnDeserializing, IJsonOnDeserialized
    {
        private bool inferRelativeMode;
        private bool freeTcpUseRelativeCompensation;
        public bool FreeTcpUseRelativeCompensation
        {
            get => freeTcpUseRelativeCompensation;
            set
            {
                // An explicit mode always wins, independent of the JSON property order.
                inferRelativeMode = false;
                SetProperty(ref freeTcpUseRelativeCompensation, value);
            }
        }

        void IJsonOnDeserializing.OnDeserializing() => inferRelativeMode = true;
        void IJsonOnDeserialized.OnDeserialized() => inferRelativeMode = false;

        private void SetRelativeParameter<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            // The relative-only version saved these fields even when all values were zero.
            // Older absolute-position projects saved an empty personalization object.
            if (inferRelativeMode) freeTcpUseRelativeCompensation = true;
            SetProperty(ref field, value, propertyName);
        }

        private double freeTcpStandardX;
        /// <summary>自由协议 R2 的目标机械 X；移动量为此值减当前机械 X，再加 X 补偿。</summary>
        public double FreeTcpStandardX
        {
            get => freeTcpStandardX;
            set => SetRelativeParameter(ref freeTcpStandardX, value);
        }

        private double freeTcpStandardY;
        /// <summary>自由协议 R2 的目标机械 Y；移动量为此值减当前机械 Y，再加 Y 补偿。</summary>
        public double FreeTcpStandardY
        {
            get => freeTcpStandardY;
            set => SetRelativeParameter(ref freeTcpStandardY, value);
        }

        private double freeTcpCompensationX;
        public double FreeTcpCompensationX
        {
            get => freeTcpCompensationX;
            set => SetRelativeParameter(ref freeTcpCompensationX, value);
        }

        private double freeTcpCompensationY;
        public double FreeTcpCompensationY
        {
            get => freeTcpCompensationY;
            set => SetRelativeParameter(ref freeTcpCompensationY, value);
        }

        private bool freeTcpInvertX;
        public bool FreeTcpInvertX
        {
            get => freeTcpInvertX;
            set => SetRelativeParameter(ref freeTcpInvertX, value);
        }

        private bool freeTcpInvertY;
        public bool FreeTcpInvertY
        {
            get => freeTcpInvertY;
            set => SetRelativeParameter(ref freeTcpInvertY, value);
        }

        private bool freeTcpInvertAngle;
        public bool FreeTcpInvertAngle
        {
            get => freeTcpInvertAngle;
            set => SetRelativeParameter(ref freeTcpInvertAngle, value);
        }
    }
}
