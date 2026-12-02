using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HalconDotNet;
using MyVision.Models.Structures;
using MyVision.ViewModels;

namespace MyVision.Views
{
    public partial class WorkView : UserControl
    {
        private ObservableCollection<Log> logs;

        public WorkView()
        {
            InitializeComponent();
            Loaded += (_, _) => AttachLogs();
            Unloaded += (_, _) => DetachLogs();
            DataContextChanged += (_, _) => { if (IsLoaded) AttachLogs(); };
            LogScrollViewer.IsVisibleChanged += (_, _) => ScrollLogsToEnd();
        }

        private void OnWindowCardMouseDown(object sender, MouseButtonEventArgs e) => SelectWindow(sender);

        private void OnImageMouseDown(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e) => SelectWindow(sender);

        private void SelectWindow(object sender)
        {
            if (DataContext is WorkViewModel work && sender is FrameworkElement { DataContext: LocalizationCellInfo cell })
            {
                work.SelectedCell = cell;
                work.SelectedInspectorTab = 0;
            }
        }

        private void AttachLogs()
        {
            var activeLogs = (DataContext as WorkViewModel)?.Logs;
            if (ReferenceEquals(logs, activeLogs))
                return;
            DetachLogs();
            logs = activeLogs;
            if (logs != null)
                logs.CollectionChanged += OnLogsChanged;
            ScrollLogsToEnd();
        }

        private void DetachLogs()
        {
            if (logs != null)
                logs.CollectionChanged -= OnLogsChanged;
            logs = null;
        }

        private void OnLogsChanged(object sender, NotifyCollectionChangedEventArgs e) => ScrollLogsToEnd();

        private void ScrollLogsToEnd()
        {
            if (LogScrollViewer.IsVisible)
                Dispatcher.BeginInvoke(new Action(LogScrollViewer.ScrollToEnd), DispatcherPriority.Loaded);
        }
    }
}
