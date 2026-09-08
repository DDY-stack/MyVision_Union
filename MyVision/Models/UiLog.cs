using System;
using System.Windows;

namespace MyVision.Models
{
    public static class UiLog
    {
        public static event Action<string>? Posted;

        public static void Post(string text)
        {
            var handler = Posted;
            if (handler == null || string.IsNullOrWhiteSpace(text))
                return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                handler(text);
            else
                dispatcher.BeginInvoke(() => handler(text));
        }
    }
}
