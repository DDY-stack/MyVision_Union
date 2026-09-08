using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MyVision.ViewModels;

namespace MyVision.Views
{
    /// <summary>
    /// WorkView.xaml 的交互逻辑
    /// </summary>
    public partial class WorkView : UserControl
    {
        public WorkView()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            SizeChanged += (_, _) => SyncRightPanelPopupSize();
            RightPanelPopup.Opened += (_, _) => SyncRightPanelPopupSize();
            RightPanelToggleHost.SizeChanged += (_, _) => SyncRightPanelPopupSize();
            PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            MyHSmartWindowControlWPF.HSmartPointerPressed -= OnHSmartPointerPressed;
            MyHSmartWindowControlWPF.HSmartPointerPressed += OnHSmartPointerPressed;
            var win = Window.GetWindow(this);
            if (win != null)
                win.SizeChanged += (_, _) => SyncRightPanelPopupSize();
            SyncRightPanelPopupSize();
        }

        void OnUnloaded(object sender, RoutedEventArgs e)
        {
            MyHSmartWindowControlWPF.HSmartPointerPressed -= OnHSmartPointerPressed;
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

        [DllImport("user32.dll")]
        static extern bool GetCursorPos(out POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        struct POINT
        {
            public int X;
            public int Y;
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

        void SyncRightPanelPopupSize()
        {
            double h = RightPanelToggleHost.ActualHeight;
            if (h <= 0)
                h = ActualHeight;
            if (h > 0)
                RightPanelOverlay.Height = h;
        }
    }
}
