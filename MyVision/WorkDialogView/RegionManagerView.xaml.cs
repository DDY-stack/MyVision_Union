using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace MyVision.WorkDialogView
{
    public class RegionModeNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is int index && Models.Structures.RegionInfo.ToolNames.TryGetValue(index, out var name)
                ? name : "请选择工具";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>
    /// RegionManagerView.xaml 的交互逻辑
    /// </summary>
    public partial class RegionManagerView : UserControl
    {
        public RegionManagerView()
        {
            InitializeComponent();
            IsVisibleChanged += (_, _) => ClearHiddenPreview();
            IsEnabledChanged += (_, _) => ClearHiddenPreview();
        }

        void ClearHiddenPreview()
        {
            if ((!IsVisible || !IsEnabled) && DataContext is WorkDialogViewModel.RegionManagerViewModel panel)
                panel.DiscardDrawingPreview();
        }

        private void RegionList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
            => SelectContainingRow(e.OriginalSource as DependencyObject);

        private void RegionList_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
            => SelectContainingRow(e.NewFocus as DependencyObject);

        private void SelectContainingRow(DependencyObject element)
        {
            if (element != null && ItemsControl.ContainerFromElement(RegionList, element) is ListBoxItem row)
                row.IsSelected = true;
        }

        private void OpenRegionMenu(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button ||
                ItemsControl.ContainerFromElement(RegionList, button) is not ListBoxItem row ||
                row.ContextMenu is not ContextMenu menu)
                return;

            row.IsSelected = true;
            menu.PlacementTarget = row;
            menu.PlacementRectangle = new Rect(button.TranslatePoint(new Point(), row), button.RenderSize);
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void RegionActionsMenu_Closed(object sender, RoutedEventArgs e)
        {
            // Return placement to WPF for the next mouse or keyboard context-menu request.
            var menu = (ContextMenu)sender;
            menu.ClearValue(ContextMenu.PlacementTargetProperty);
            menu.ClearValue(ContextMenu.PlacementRectangleProperty);
            menu.ClearValue(ContextMenu.PlacementProperty);
        }

        private void RegionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.OriginalSource != RegionList || RegionList.SelectedItem is not { } selected)
                return;
            RegionList.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ReferenceEquals(RegionList.SelectedItem, selected))
                    RegionList.ScrollIntoView(selected);
            }));
        }
    }
    public class ListToStringConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is IEnumerable<string> list)
            {
                return string.Join(", ", list);
            }
            return string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
