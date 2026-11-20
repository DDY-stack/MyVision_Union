using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MyVision.ViewModels;

namespace MyVision.Views
{
    /// <summary>
    /// WorkView.xaml 的交互逻辑
    /// </summary>
    public partial class WorkView : UserControl
    {
        static readonly MethodInfo PopupUpdatePosition =
            typeof(Popup).GetMethod("UpdatePosition", BindingFlags.Instance | BindingFlags.NonPublic);

        const int GWL_EXSTYLE = -20;
        const int GWL_HWNDPARENT = -8;
        const int WS_EX_TOPMOST = 0x00000008;
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOACTIVATE = 0x0010;
        static readonly IntPtr HwndNoTopMost = new IntPtr(-2);

        Window _hostWindow;
        ObservableCollection<Log> _logs;

        public WorkView()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            DataContextChanged += (_, _) => AttachLogs();
            SizeChanged += (_, _) => SyncRightPanelPopup();
            RightPanelPopup.Opened += OnRightPanelPopupOpened;
            RightPanelToggleHost.SizeChanged += (_, _) => SyncRightPanelPopup();
            PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            MyHSmartWindowControlWPF.HSmartPointerPressed -= OnHSmartPointerPressed;
            MyHSmartWindowControlWPF.HSmartPointerPressed += OnHSmartPointerPressed;
            AttachHostWindow(Window.GetWindow(this));
            AttachLogs();
            SyncRightPanelPopup();
        }

        void OnUnloaded(object sender, RoutedEventArgs e)
        {
            MyHSmartWindowControlWPF.HSmartPointerPressed -= OnHSmartPointerPressed;
            DetachLogs();
            DetachHostWindow();
        }

        void AttachHostWindow(Window win)
        {
            if (ReferenceEquals(_hostWindow, win))
                return;
            DetachHostWindow();
            _hostWindow = win;
            if (_hostWindow == null)
                return;
            _hostWindow.LocationChanged += OnHostWindowChanged;
            _hostWindow.SizeChanged += OnHostWindowChanged;
            _hostWindow.StateChanged += OnHostWindowChanged;
            _hostWindow.Activated += OnHostActivated;
        }

        void DetachHostWindow()
        {
            if (_hostWindow == null)
                return;
            _hostWindow.LocationChanged -= OnHostWindowChanged;
            _hostWindow.SizeChanged -= OnHostWindowChanged;
            _hostWindow.StateChanged -= OnHostWindowChanged;
            _hostWindow.Activated -= OnHostActivated;
            _hostWindow = null;
        }

        void OnHostWindowChanged(object sender, EventArgs e)
        {
            SyncRightPanelPopup();
        }

        void OnHostActivated(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(AttachPopupZOrder), DispatcherPriority.Loaded);
        }

        void OnRightPanelPopupOpened(object sender, EventArgs e)
        {
            SyncRightPanelPopup();
            Dispatcher.BeginInvoke(new Action(AttachPopupZOrder), DispatcherPriority.Loaded);
            ScrollLogsToEnd();
        }

        void AttachLogs()
        {
            var logs = (DataContext as WorkViewModel)?.Logs;
            if (ReferenceEquals(_logs, logs))
                return;
            DetachLogs();
            _logs = logs;
            if (_logs != null)
                _logs.CollectionChanged += OnLogsChanged;
        }

        void DetachLogs()
        {
            if (_logs == null)
                return;
            _logs.CollectionChanged -= OnLogsChanged;
            _logs = null;
        }

        void OnLogsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            ScrollLogsToEnd();
        }

        void ScrollLogsToEnd()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                LogScrollViewer?.UpdateLayout();
                LogScrollViewer?.ScrollToEnd();
            }), DispatcherPriority.Loaded);
        }

        void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsInside(e.OriginalSource as DependencyObject, RightPanelToggleHost) || IsPointerInRightPanel())
                return;
            CollapseRightPanel();
        }

        void OnHSmartPointerPressed(object sender, System.EventArgs e)
        {
            if (IsPointerInRightPanel())
                return;
            CollapseRightPanel();
        }

        bool IsPointerInRightPanel()
        {
            if (RightPanelToggleHost.IsMouseOver)
                return true;
            if (RightPanelPopup.IsMouseOver || RightPanelOverlay.IsMouseOver)
                return true;

            var screen = GetCursorScreenPos();
            if (IsScreenPointIn(RightPanelToggleHost, screen))
                return true;
            return RightPanelPopup.IsOpen && IsScreenPointIn(RightPanelOverlay, screen);
        }

        static bool IsScreenPointIn(FrameworkElement element, Point screen)
        {
            if (element == null || !element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return false;
            try
            {
                var origin = element.PointToScreen(new Point(0, 0));
                return new Rect(origin, new Size(element.ActualWidth, element.ActualHeight)).Contains(screen);
            }
            catch
            {
                return false;
            }
        }

        static Point GetCursorScreenPos()
        {
            GetCursorPos(out var p);
            return new Point(p.X, p.Y);
        }

        void CollapseRightPanel()
        {
            if (!IsVisible || DataContext is not WorkViewModel vm || !vm.IsRightPanelExpanded)
                return;
            vm.IsRightPanelExpanded = false;
        }

        static bool IsInside(DependencyObject source, DependencyObject ancestor)
        {
            while (source != null)
            {
                if (source == ancestor)
                    return true;
                if (source is Visual || source is System.Windows.Media.Media3D.Visual3D)
                    source = VisualTreeHelper.GetParent(source);
                else
                    source = LogicalTreeHelper.GetParent(source);
            }
            return false;
        }

        void SyncRightPanelPopup()
        {
            double h = RightPanelToggleHost.ActualHeight;
            if (h <= 0)
                h = ActualHeight;
            if (h > 0)
                RightPanelOverlay.Height = h;
            RepositionRightPanelPopup();
            AttachPopupZOrder();
        }

        void RepositionRightPanelPopup()
        {
            if (!RightPanelPopup.IsOpen)
                return;
            if (PopupUpdatePosition != null)
            {
                PopupUpdatePosition.Invoke(RightPanelPopup, null);
                return;
            }
            double offset = RightPanelPopup.HorizontalOffset;
            RightPanelPopup.HorizontalOffset = offset + 0.1;
            RightPanelPopup.HorizontalOffset = offset;
        }

        void AttachPopupZOrder()
        {
            var popupHwnd = GetPopupHwnd();
            var ownerHwnd = GetHostHwnd();
            if (popupHwnd == IntPtr.Zero || ownerHwnd == IntPtr.Zero)
                return;

            var ex = GetWindowLongPtr(popupHwnd, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOPMOST) != 0)
            {
                long cleared = ex & ~WS_EX_TOPMOST;
                SetWindowLongPtr(popupHwnd, GWL_EXSTYLE,
                    IntPtr.Size == 8 ? new IntPtr(cleared) : new IntPtr((int)cleared));
            }

            SetWindowLongPtr(popupHwnd, GWL_HWNDPARENT, ownerHwnd);
            SetWindowPos(popupHwnd, HwndNoTopMost, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        IntPtr GetHostHwnd()
        {
            return _hostWindow == null ? IntPtr.Zero : new WindowInteropHelper(_hostWindow).Handle;
        }

        IntPtr GetPopupHwnd()
        {
            if (RightPanelOverlay == null || !RightPanelOverlay.IsLoaded)
                return IntPtr.Zero;
            return (PresentationSource.FromVisual(RightPanelOverlay) as HwndSource)?.Handle ?? IntPtr.Zero;
        }

        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
        static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
        {
            return IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));
        }

        static void SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value)
        {
            if (IntPtr.Size == 8)
                SetWindowLongPtr64(hWnd, nIndex, value);
            else
                SetWindowLong32(hWnd, nIndex, value.ToInt32());
        }

        [StructLayout(LayoutKind.Sequential)]
        struct POINT
        {
            public int X;
            public int Y;
        }
    }
}
