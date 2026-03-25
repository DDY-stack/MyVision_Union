using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Media;

namespace WpfConverter
{
    public class StringToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string stringValue)
            {
                try
                {
                    Color color = (Color)ColorConverter.ConvertFromString(stringValue);
                    return new SolidColorBrush(color);
                }
                catch (Exception)
                {

                    return new SolidColorBrush(Colors.Black);
                }
            }
            return new SolidColorBrush(Colors.Olive);
            //if (value is string stringValue)
            //{
            //    if (stringValue == "Red")
            //    {
            //        return new SolidColorBrush(Colors.Red);
            //    }
            //    else if(stringValue == "Gray")
            //    {
            //        return new SolidColorBrush(Colors.Gray);
            //    }
            //    else if (stringValue == "DarkRed")
            //    {
            //        return new SolidColorBrush(Colors.DarkRed);
            //    }
            //    else
            //    {
            //        return new SolidColorBrush(Colors.Yellow);
            //    }
            //}
            //return new SolidColorBrush(Colors.White);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
