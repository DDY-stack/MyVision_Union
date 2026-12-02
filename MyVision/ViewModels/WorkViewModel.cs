using DryIoc;
using HalconDotNet;
using Microsoft.Win32;
using MS.WindowsAPICodePack.Internal;
using MyLibrary0;
using MyVision.Models;
using MyVision.Models.CommunicationClasses;
using MyVision.Models.Observers;
using MyVision.Models.Structures;
using MyVision.Models.Tools;
using MyVision.WorkDialogViewModel;
using Newtonsoft.Json.Linq;
using NLog;
using OnnxLibary;
using OpenCvSharp.Flann;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Data.Common;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MyVision.ViewModels
{
    public class WorkViewModel : BindableBase, IImageObserver
    {
        IDialogService dialogService { get; set; }
        IRegionManager regionManager { get; set; }
        IImageObservable imageObservable { get; set; }
        TcpServerHelper server {  get; set; }

        Logger logger = LogManager.GetCurrentClassLogger();
        private ObservableCollection<Log> logs = new();
        public ObservableCollection<Log> Logs
        {
            get { return logs; }
            set { SetProperty(ref logs, value); }
        }

        CancellationTokenSource cts = new CancellationTokenSource();
        private int uniformGridColumnsNum = 1;
        public int UniformGridColumnsNum
        {
            get { return uniformGridColumnsNum; }
            set { SetProperty(ref uniformGridColumnsNum, value); }
        }

        private Visibility isLoading = Visibility.Hidden;
        public Visibility IsLoading
        {
            get { return isLoading; }
            set { SetProperty(ref isLoading, value); }
        }

        private string state = "开始运行";
        public string State
        {
            get { return state; }
            set { SetProperty(ref state, value); }
        }

        private bool isChangeable = true;
        public bool IsChangeable
        {
            get { return isChangeable; }
            set { SetProperty(ref isChangeable, value); }
        }

        private bool isStartable = true;
        public bool IsStartable
        {
            get { return isStartable; }
            set { SetProperty(ref isStartable, value); }
        }

        public bool IsRunning => State == "停止运行";

        private int projectIndex = -1;
        public int ProjectIndex
        {
            get { return projectIndex; }
            set { SetProperty(ref projectIndex, value); }
        }

        private int sessionsNum = 0;
        public int SessionsNum
        {
            get { return sessionsNum; }
            set { SetProperty(ref sessionsNum, value); }
        }

        public ProcessingViewModel ProcessingPanel { get; } = new();
        public RegionManagerViewModel RegionPanel { get; }

        private LocalizationCellInfo selectedCell;
        public LocalizationCellInfo SelectedCell
        {
            get => selectedCell;
            set
            {
                if (ReferenceEquals(selectedCell, value) ||
                    (value != null && GlobalData.Instance.proInfo?.LocalizationCellInfos?.Contains(value) != true))
                    return;
                if (selectedCell != null)
                    selectedCell.IsSelected = false;
                if (value != null)
                    value.IsSelected = true;
                ProcessingPanel.SetCell(value);
                RegionPanel.SetCell(value);
                SetProperty(ref selectedCell, value);
            }
        }

        private int selectedInspectorTab;
        public int SelectedInspectorTab
        {
            get => selectedInspectorTab;
            set => SetProperty(ref selectedInspectorTab, value);
        }

        private int selectedManagementTab;
        public int SelectedManagementTab
        {
            get => selectedManagementTab;
            set => SetProperty(ref selectedManagementTab, value);
        }

        private ProInfo observedProject;
        private ObservableCollection<LocalizationCellInfo> observedCells;

        public bool _isHDevEngineInit = false;


        #region Cmd声明
        public DelegateCommand LoadProjectCmd { get; set; }
        public DelegateCommand NewProjectCmd { get; set; }
        public DelegateCommand DelProjectCmd { get; set; }
        public DelegateCommand AddLocalizationCellCmd { get; set; }
        public DelegateCommand SaveCmd { get; set; }
        public DelegateCommand StartCmd { get; set; }
        public DelegateCommand StopCmd { get; set; }
        public DelegateCommand RunOrStopCmd { get; set; }
        public DelegateCommand SelectScriptCmd { get; set; }
        public DelegateCommand<LocalizationCellInfo> RunningCmd { get; set; }
        public DelegateCommand<LocalizationCellInfo> DelLocalizationCellCmd { get; set; }
        #endregion
        public WorkViewModel(IDialogService dialogService, IRegionManager regionManager, IImageObservable imageObservable)
            : this(dialogService, regionManager, imageObservable, new TcpServerHelper(8052))
        {
        }

        internal WorkViewModel(IDialogService dialogService, IRegionManager regionManager, IImageObservable imageObservable,
            TcpServerHelper tcpServer)
        {
            RegionPanel = new RegionManagerViewModel(dialogService);
            GlobalData.Instance.PropertyChanged += OnProjectChanged;
            RefreshWindowSelection();
            try
            {
                this.dialogService = dialogService;
                this.regionManager = regionManager;
                this.imageObservable = imageObservable;
                imageObservable.Add(this);
                UiLog.Posted += OnUiLog;
                server = tcpServer;
                server.OnNewRequestReceived += ProcessClientRequest;
                server.ErrorOccurred += ProcessServerError;
                server.Start();
                LoadProjectCmd = new DelegateCommand(async () =>
                {
                    if (IsChangeable)
                    {
                        IsChangeable = false;
                        IsStartable = false;
                        IsLoading = Visibility.Visible;
                        await Task.Run(() =>
                        {
                            if (ProjectIndex != -1)
                            {
                                if (!GlobalData.Instance.LoadProject(GlobalData.Instance.ProjectList[ProjectIndex]))
                                {
                                    ProjectIndex = GlobalData.Instance.ProjectList.IndexOf(GlobalData.Instance.ProjectSelected);
                                }
                                else
                                {
                                    Init();
                                }
                            }
                        });
                        IsLoading = Visibility.Hidden;
                        IsChangeable = true;
                        IsStartable=true;
                    }
                });
                NewProjectCmd = new DelegateCommand(() =>
                {
                    try
                    {
                        DialogParameters dialogParameters = new DialogParameters();
                        dialogService.ShowDialog("NewProjectView", dialogParameters, callback => { });
                        Init();
                        ProjectIndex = GlobalData.Instance.ProjectList.IndexOf(GlobalData.Instance.ProjectSelected);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message);
                    }
                });
                DelProjectCmd = new DelegateCommand(() =>
                {
                    try
                    {
                        if (GlobalData.Instance.ProjectSelected == "")
                        {
                            MessageBox.Show("请先选择项目或新建项目！");
                            return;
                        }
                        // 显示确认对话框
                        MessageBoxResult result = MessageBox.Show(
                            "确定要删除当前项目吗？",
                            "删除确认",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning);
                        if (result == MessageBoxResult.Yes)
                        {
                            Directory.Delete(AppDomain.CurrentDomain.BaseDirectory + "Config\\" + GlobalData.Instance.ProjectSelected, true);
                            GlobalData.Instance.ProjectList.Remove(GlobalData.Instance.ProjectSelected);
                            GlobalData.Instance.proInfo = new ProInfo();
                            ProjectIndex = -1;
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message);
                    }
                });
                AddLocalizationCellCmd = new DelegateCommand(() =>
                {
                    if (GlobalData.Instance.ProjectSelected == "")
                    {
                        MessageBox.Show("请先选择项目或新建项目！");
                        return;
                    }
                    DialogParameters dialogParameters = new DialogParameters();
                    dialogService.ShowDialog("NewWindowView", dialogParameters, callback => { });
                    GlobalData.Instance.Save();
                });
                SaveCmd = new DelegateCommand(() =>
                {
                    if (GlobalData.Instance.ProjectSelected == "")
                    {
                        MessageBox.Show("请先选择项目或新建项目！");
                        return;
                    }
                    if (GlobalData.Instance.Save())
                    {
                        MessageBox.Show("保存成功！");
                    }
                });
                StartCmd = new DelegateCommand(StartRun);
                StopCmd = new DelegateCommand(StopRun);
                RunOrStopCmd = new DelegateCommand(RunOrStop);
                SelectScriptCmd = new DelegateCommand(() =>
                {
                    try
                    {
                        OpenFileDialog of = new OpenFileDialog
                        {
                            Title = "选择脚本",
                            Filter = "脚本文件|*.hdev|所有文件|*.*",
                            DefaultExt = ".hdev",
                            Multiselect = false,
                            InitialDirectory = AppDomain.CurrentDomain.BaseDirectory + "PictureScript"
                        };
                        if (of.ShowDialog() == true)
                        {
                            GlobalData.Instance.proInfo.HDevProgramInfo.Load(of.FileName);
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message);
                    }
                });
                RunningCmd = new DelegateCommand<LocalizationCellInfo>((info) =>
                {
                    try
                    {
                        DialogParameters dialogParameters = new DialogParameters();
                        dialogParameters.Add("LocalizationCellInfo", info);
                        dialogService.ShowDialog("PredictImageView", dialogParameters, callback =>
                        {
                            if (callback.Result == ButtonResult.OK
                                && callback.Parameters != null
                                && callback.Parameters.ContainsKey("ImageFiles"))
                            {
                                dialogService.Show("PredictFolderView", callback.Parameters, _ => { });
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message);
                    }
                });
                DelLocalizationCellCmd = new DelegateCommand<LocalizationCellInfo>((info) =>
                {
                    try
                    {
                        // 显示确认对话框
                        MessageBoxResult result = MessageBox.Show(
                            "确定要删除此窗口吗？",
                            "删除确认",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning);

                        if (result == MessageBoxResult.Yes)
                        {
                            if (GlobalData.Instance.proInfo.LocalizationCellInfos.Remove(info))
                            {
                                foreach (var region in info.HalconWindowInfo.Regions)
                                    region.DisposeInspectionModels();
                            }
                            GlobalData.Instance.Save();
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message);
                    }
                });
                logger.Info("软件启动正常");
            }
            catch (Exception ex)
            {
                logger.Info($"软件启动异常：{ex.Message}");
            }
        }
        void Init()
        {
            try
            {
                if (GlobalData.Instance.proInfo.HDevProgramInfo.PositionScriptPath != "")
                {
                    if (!_isHDevEngineInit)
                    {
                        HDevEngine engine = new HDevEngine();
                        _isHDevEngineInit = true;
                    }
                    GlobalData.Instance.proInfo.HDevProgramInfo.Load(GlobalData.Instance.proInfo.HDevProgramInfo.PositionScriptPath);
                }
                foreach(var cell in GlobalData.Instance.proInfo.LocalizationCellInfos)
                {
                    try
                    {
                        cell.Init();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"{cell.CellName} 初始化失败：{ex.Message}");
                    }
                }
                Task.Run(async () =>
                {
                    while (true)
                    {
                        SessionsNum = server._activeSessions.Count;
                        foreach(var cell in GlobalData.Instance.proInfo.LocalizationCellInfos)
                        {
                            cell.QueueNum = cell.imageQueue.Count;
                        }
                        await Task.Delay(200);
                    }
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void RunOrStop()
        {
            if (IsRunning)
                StopRun();
            else
                StartRun();
        }

        public void StartRun()
        {
            try
            {
                if (IsRunning)
                    return;
                if (GlobalData.Instance.ProjectSelected == "")
                {
                    MessageBox.Show("请先选择项目或新建项目！");
                    return;
                }
                IsChangeable = false;
                cts = new CancellationTokenSource();
                var runToken = cts.Token;
                foreach (var info in GlobalData.Instance.proInfo.LocalizationCellInfos)
                {
                    if (info.IsRun)
                    {
                        var imageQueue = new BlockingCollection<ImageInfo>();
                        info.imageQueue = imageQueue;
                        Task.Run(() =>
                        {
                            while (!runToken.IsCancellationRequested)
                            {
                                try
                                {
                                    var ImgInfo = imageQueue.Take(runToken);
                                    try
                                    {
                                        bool result = info.Run(ImgInfo);
                                        ResultReturn(ImgInfo, Convert.ToInt32(result));
                                    }
                                    catch (Exception ex)
                                    {
                                        logger.Error(ex, $"{info.CellName} 检测异常");
                                        ResultReturn(ImgInfo, 2);
                                    }
                                    finally
                                    {
                                        try { ImgInfo.Image?.Dispose(); } catch { }
                                        ImgInfo.Image = null;
                                    }
                                }
                                catch (Exception e)
                                {
                                    if (e.Message != "A task was canceled." && e.Message != "The operation was canceled.")
                                    {
                                        if (e is AggregateException ae)
                                            logger.Info(string.Join(" | ", ae.Flatten().InnerExceptions.Select(x => x.ToString())));
                                        else
                                            logger.Info(e.ToString());
                                    }
                                }
                            }
                        });
                    }
                }
                State = "停止运行";
                RaisePropertyChanged(nameof(IsRunning));
                OnUiLog("开始运行");
            }
            catch (Exception e)
            {
                IsChangeable = true;
                MessageBox.Show(e.Message);
                Application.Current.Dispatcher.Invoke(() =>
                {
                    OnUiLog(e.Message);
                });
            }
        }

        public void StopRun()
        {
            try
            {
                if (!IsRunning)
                    return;
                cts?.Cancel();
                State = "开始运行";
                RaisePropertyChanged(nameof(IsRunning));
                OnUiLog("停止运行");
                IsChangeable = true;
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
                Application.Current.Dispatcher.Invoke(() =>
                {
                    OnUiLog(e.Message);
                });
            }
        }

        /// <summary>
        /// 将结果返回
        /// </summary>
        /// <param name="ImgInfo"></param>
        /// <param name="resultIndex">0:NG 1:OK 2:ERR</param>
        async void ResultReturn(ImageInfo ImgInfo,int resultIndex)
        {
            switch (ImgInfo.imageSource)
            {
                case ImageSource.TX1:
                    var txinfo = new TxTcpInfo<object>();
                    var context = ImgInfo.parameters[ImageSource.TX1] as TcpRequestContext;
                    try
                    {
                        if (resultIndex == 1)
                        {
                            txinfo.errCode = "0";
                            txinfo.success = true;
                            logger.Info($"{ImgInfo.key}->OK");
                        }
                        else if (resultIndex == 0)
                        {
                            txinfo.errCode = "1";
                            txinfo.success = false;
                            logger.Info($"{ImgInfo.key}->NG");
                        }
                        else
                        {
                            txinfo.success = false;
                            txinfo.errCode = "err";
                            logger.Info($"{ImgInfo.key}->ERR");
                        }
                        if (ImgInfo.Style == 100)
                            txinfo.result = Array.Empty<object>();
                        await context.SendResponseAsync(txinfo.ToString(), closeAfterSend: !GlobalData.Instance.sysInfo.IsTcpLongConnection);
                    }
                    catch
                    {
                        txinfo.success = false;
                        txinfo.errCode = "err";
                        await context.SendResponseAsync(txinfo.ToString(), closeAfterSend: !GlobalData.Instance.sysInfo.IsTcpLongConnection);
                    }
                    break;

                case ImageSource.TX2:
                    GlobalData.Instance.queueManager.Enqueue(ImgInfo.key, resultIndex);
                    break;

            }
        }

        private void OnProjectChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(GlobalData.proInfo) || e.PropertyName == nameof(ProInfo.LocalizationCellInfos))
                RefreshWindowSelection();
        }

        private void OnCellsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            var added = e.Action == NotifyCollectionChangedAction.Add ? e.NewItems[0] as LocalizationCellInfo : null;
            RefreshWindowSelection(added);
        }

        private void RefreshWindowSelection(LocalizationCellInfo added = null)
        {
            // Loading a project can replace the model on a worker thread.
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(() => RefreshWindowSelection(added)));
                return;
            }

            var project = GlobalData.Instance.proInfo;
            if (!ReferenceEquals(project, observedProject))
            {
                if (observedProject != null)
                    observedProject.PropertyChanged -= OnProjectChanged;
                observedProject = project;
                if (project != null)
                    project.PropertyChanged += OnProjectChanged;
            }
            var cells = project?.LocalizationCellInfos;
            if (!ReferenceEquals(cells, observedCells))
            {
                if (observedCells != null)
                    observedCells.CollectionChanged -= OnCellsChanged;
                observedCells = cells;
                if (cells != null)
                    cells.CollectionChanged += OnCellsChanged;
            }
            UniformGridColumnsNum = Math.Max(1, Math.Min(cells?.Count ?? 0, GlobalData.Instance.sysInfo.WindowColNums));
            if (added != null && cells?.Contains(added) == true)
                SelectedCell = added;
            else if (SelectedCell == null || cells?.Contains(SelectedCell) != true)
                SelectedCell = cells?.FirstOrDefault();
        }

        public void Update(ImageInfo image)
        {
            var info = LocalizationCellInfo.Find(image.key);
            if (info != null && IsRunning && info.IsRun && info.ProcessInfo.IsTcpTrigger)
            {
                info.imageQueue.Add(image);
                return;
            }

            logger.Info(info == null ? "未找到对应的窗口！" : $"{info.CellName} 未启用或未开启 TCP 检测");
            image.Image?.Dispose();
            image.Image = null;
            ResultReturn(image, 2);
        }

        private async void ProcessClientRequest(object sender, TcpRequestContext context)
        {
            try
            {
                logger.Info($"{context.RequestMessage}");
                string pictruePath = RegexTool.GetJValue(context.RequestMessage, "path");
                string id = RegexTool.GetJValue(context.RequestMessage, "id");
                string code = RegexTool.GetJValue(context.RequestMessage, "code");
                string style = RegexTool.GetJValue(context.RequestMessage, "style",false);
                if (id.Contains("null"))
                {
                    var imageinfo = new ImageInfo
                    {
                        key = id,
                        imageSource = ImageSource.TX1
                    };
                    imageinfo.parameters.Add(ImageSource.TX1, context);
                    ResultReturn(imageinfo, 1);
                    return;
                }
                if (style == "38" || style == "27" || style == "100")
                {
                    if (State != "停止运行")
                    {
                        logger.Info("TCP已监听但未开始运行");
                        var idle = new ImageInfo { key = id, imageSource = ImageSource.TX1 };
                        idle.parameters.Add(ImageSource.TX1, context);
                        ResultReturn(idle, 2);
                        return;
                    }
                }

                if (style == "38")
                {
                    var imageinfo = new ImageInfo
                    {
                        key = id,
                        Code = code,
                        Image = await LoadHImageWithRetry(pictruePath),
                        imageSource = ImageSource.TX1
                    };
                    imageinfo.parameters.Add(ImageSource.TX1, context);
                    imageObservable.Notify(imageinfo);
                }
                else if (style == "27")
                {
                    var imageinfo = new ImageInfo
                    {
                        key = id,
                        Code = code,
                        Image = await LoadHImageWithRetry(pictruePath),
                        imageSource = ImageSource.TX2
                    };
                    imageinfo.parameters.Add(ImageSource.TX2, context);
                    imageObservable.Notify(imageinfo);
                }
                else if (style == "100")
                {
                    string aiModel = RegexTool.GetJValue(context.RequestMessage, "ai_model");
                    var imageinfo = new ImageInfo
                    {
                        key = aiModel,
                        Code = code,
                        Style = 100,
                        Image = await LoadHImageWithRetry(pictruePath),
                        imageSource = ImageSource.TX1
                    };
                    imageinfo.parameters.Add(ImageSource.TX1, context);
                    imageObservable.Notify(imageinfo);
                }
                else if(style == "70")
                {
                    int waitSec = GlobalData.Instance.sysInfo.ResultWaitTimeoutSeconds;
                    if (waitSec < 1) waitSec = 1;
                    var result = await GlobalData.Instance.queueManager.DequeueAsync(id, TimeSpan.FromSeconds(waitSec));
                    var imageinfo = new ImageInfo
                    {
                        key = id,
                        Image = new HImage(),
                        imageSource = ImageSource.TX1
                    };
                    imageinfo.parameters.Add(ImageSource.TX1, context);
                    ResultReturn(imageinfo, result);
                }
            }
            catch (Exception e)
            {
                logger.Info($"处理出错: {e.Message}");
                Application.Current.Dispatcher.Invoke(() =>
                {
                    OnUiLog(e.Message);
                });
            }
        }
        private async void ProcessServerError(Exception e)
        {
            logger.Info(e.Message);
            Application.Current.Dispatcher.Invoke(() =>
            {
                OnUiLog(e.Message);
            });
        }

        /// <summary>
        /// 读图失败时延迟 100ms 再试一次（应对文件尚未写完等情况）
        /// </summary>
        static async Task<HImage> LoadHImageWithRetry(string path)
        {
            try
            {
                return new HImage(path);
            }
            catch
            {
                await Task.Delay(100);
                return new HImage(path);
            }
        }

        void OnUiLog(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                AppendUiLog(text);
            else
                dispatcher.BeginInvoke(new Action(() => AppendUiLog(text)));
        }

        void AppendUiLog(string text)
        {
            Logs.Add(new Log(text));
            while (Logs.Count > 200)
                Logs.RemoveAt(0);
        }
    }

    public class Log
    {
        public string Time { get; set; }
        public string Text { get; set; }
        public Log(string text)
        {
            Time = DateTime.Now.ToString("HH:mm:ss");
            Text = text;
        }
    }
}
