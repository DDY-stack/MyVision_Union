using MyVision.Views;
using Prism.Commands;
using Prism.Ioc;
using Prism.Mvvm;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace MyVision.ViewModels
{
    public class BaseDialogViewModel : BindableBase, IDialogAware
    {
        public BaseDialogViewModel()
        {
            Title = string.Empty;
            SaveCommand = new DelegateCommand(Save);
            CancelCommand = new DelegateCommand(Cancel);
        }

        public DelegateCommand SaveCommand { get; private set; }
        public DelegateCommand CancelCommand { get; private set; }

        private string title = string.Empty;
        public string Title
        {
            get { return title; }
            set { SetProperty(ref title, value); }
        }

        public event Action<IDialogResult> RequestClose;

        public virtual void Save()
        {
            RequestClose?.Invoke(new DialogResult(ButtonResult.OK));
        }

        private void Cancel()
        {
            RequestClose?.Invoke(new DialogResult(ButtonResult.No));
        }

        public void Save(DialogParameters param)
        {
            RequestClose?.Invoke(new DialogResult(ButtonResult.OK, param));
        }

        public bool CanCloseDialog()
        {
            return true;
        }

        public virtual void OnDialogClosed()
        {
            RequestClose?.Invoke(new DialogResult(ButtonResult.OK));
        }

        public virtual void OnDialogOpened(IDialogParameters parameters)
        {
        }
    }

    public class DialogCacheService
    {
        private readonly IDialogService _dialogService;
        private readonly IContainerProvider _container;
        private readonly Dictionary<string, Window> _windows = new();

        public DialogCacheService(IDialogService dialogService, IContainerProvider container)
        {
            _dialogService = dialogService;
            _container = container;
        }

        public void Show(string viewName, string windowName, IDialogParameters parameters = null, double? width = null, double? height = null)
        {
            if (_windows.TryGetValue(viewName, out var cachedWindow))
            {
                // ✅ 如果窗口已存在且已加载、
                if (cachedWindow.IsLoaded)
                {
                    //说明已经打开了且处于显示状态
                    if (cachedWindow.IsVisible)
                    {
                        return;
                    }
                    //但目前是隐藏的，就复用显示它
                    else
                    {
                        cachedWindow.Show();
                    }

                    return;
                }
            }

            // 👉 调用原生 Prism 弹窗创建
            _dialogService.Show(viewName, parameters ?? new DialogParameters(), _ => { }, windowName);

            // ⏳ 延迟一段时间再检查窗口实例是否创建完毕（防止 Content == null）
            Task.Delay(100).ContinueWith(_ =>
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    var win = Application.Current.Windows
                        .OfType<DialogWindowBase2>() // 你注册的弹窗类型
                        .FirstOrDefault(w =>
                            w.IsLoaded &&
                            w.Content is FrameworkElement fe &&
                            fe.GetType().Name == viewName);

                    if (win != null)
                    {
                        _windows[viewName] = win;
                        if (width != null)
                        {
                            win.Width = width.Value; // 设置指定宽度
                        }
                        if (height != null)
                        {
                            win.Height = height.Value; // 设置指定高度
                        }
                    }
                });
            });
        }

        public void Hide(string viewName)
        {
            if (_windows.TryGetValue(viewName, out var window) && window.IsVisible)
            {
                window.Hide(); // 👈 不 Close，只隐藏
            }
        }
    }
}
