using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Text;

namespace MyVision.Models.Personalized
{
    public class PersonalizedConfig:BindableBase
    {
        private CYsteel cysteel = new CYsteel();
        /// <summary>
        /// 长盈钢片个性化配置
        /// </summary>
        public CYsteel CYsteel
        {
            get { return cysteel; }
            set { SetProperty(ref cysteel, value); }
        }

    }
}
