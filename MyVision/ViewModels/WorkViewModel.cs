using DryIoc;
using HalconDotNet;
using Microsoft.Win32;
using MS.WindowsAPICodePack.Internal;
using MyLibrary0;
using MyVision.Models;
using MyVision.Models.Camera;
using MyVision.Models.CommunicationClasses;
using MyVision.Models.Observers;
using MyVision.Models.Structures;
using MyVision.Models.Tools;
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
    public class WorkViewModel: BindableBase,IImageObserver, ICameraObserver
    {
        IDialogService dialogService { get; set; }
        IRegionManager regionManager { get; set; }
        IImageObservable imageObservable { get; set; }
        public CameraService CameraService { get; }
        readonly FreeTcpPositioningService freeTcp;
        TcpServerHelper server {  get; set; }

        Logger logger = LogManager.GetCurrentClassLogger();
        private ObservableCollection<Log> logs = new();
        public ObservableCollection<Log> Logs
        {
            get { return logs; }
            set { SetProperty(ref logs, value); }
        }

        CancellationTokenSource cts = new CancellationTokenSource();
        readonly ConcurrentDictionary<string, DateTime> modbusFailLogAt = new();
        readonly ConcurrentDictionary<string, byte> pendingCameraPreviews = new();
        readonly ConcurrentDictionary<string, ColorMachineHandshake> colorMachineByCell = new();
        readonly ConcurrentDictionary<LocalizationCellInfo, BnTriggerRun> bnCycles = new();

        sealed class BnTriggerRun
        {
            public BnModbusCycle Cycle;
            public string Ip;
            public int Port;
            public string TriggerAddress;
            public string DoneAddress;
            public bool DoneCleared;
            public bool Dispatched;
        }

        sealed class ColorMachineHandshake
        {
            public readonly object Gate = new();
            public readonly HashSet<string> TriggerAddresses = new(StringComparer.OrdinalIgnoreCase);
            public readonly List<(string Ip, int Port, string Address)> DoneTargets = new();
            public int PendingRuns;
            public bool GrabFailed;
        }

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

        private bool isRightPanelExpanded = false;
        public bool IsRightPanelExpanded
        {
            get => isRightPanelExpanded;
            set
            {
                if (SetProperty(ref isRightPanelExpanded, value))
                    RaisePropertyChanged(nameof(RightPanelToggleGlyph));
            }
        }

        public string RightPanelToggleGlyph => IsRightPanelExpanded ? ">" : "<";

        private bool isLeftPanelExpanded = false;
        public bool IsLeftPanelExpanded
        {
            get => isLeftPanelExpanded;
            set
            {
                if (SetProperty(ref isLeftPanelExpanded, value))
                    RaisePropertyChanged(nameof(LeftPanelToggleGlyph));
            }
        }

        public string LeftPanelToggleGlyph => IsLeftPanelExpanded ? "<" : ">";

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
        public DelegateCommand<LocalizationCellInfo> ShotTestCmd { get; set; }
        public DelegateCommand<LocalizationCellInfo> RunningCmd { get; set; }
        public DelegateCommand<LocalizationCellInfo> ProcessingManagerCmd { get; set; }
        public DelegateCommand<LocalizationCellInfo> SetLightInfoCmd { get; set; }
        public DelegateCommand<LocalizationCellInfo> CalibrationCmd { get; set; }
        public DelegateCommand<LocalizationCellInfo> RegionManagerCmd { get; set; }
        public DelegateCommand<LocalizationCellInfo> DelLocalizationCellCmd { get; set; }
        public DelegateCommand ToggleRightPanelCmd { get; set; }
        public DelegateCommand ToggleLeftPanelCmd { get; set; }
        #endregion
        public WorkViewModel(IDialogService dialogService, IRegionManager regionManager,IImageObservable imageObservable,
            CameraService cameraService, ICameraObservable cameraObservable, FreeTcpPositioningService freeTcp)
        {
            this.freeTcp = freeTcp;
            try
            {
                this.dialogService = dialogService;
                this.regionManager = regionManager;
                this.imageObservable = imageObservable;
                CameraService = cameraService;
                imageObservable.Add(this);
                cameraObservable.Add(this);
                UiLog.Posted += OnUiLog;
                server = new TcpServerHelper(8052);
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
                        bool loaded = false;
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
                                    loaded = true;
                                }
                            }
                        });
                        if (loaded)
                            CameraService.OpenProjectCamerasIfNeeded();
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
                        CameraService.OpenProjectCamerasIfNeeded();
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
                            CameraService.CloseAllDevice();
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
                    CellNumCorrect();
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
                ToggleRightPanelCmd = new DelegateCommand(() => IsRightPanelExpanded = !IsRightPanelExpanded);
                ToggleLeftPanelCmd = new DelegateCommand(() => IsLeftPanelExpanded = !IsLeftPanelExpanded);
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
                ShotTestCmd = new DelegateCommand<LocalizationCellInfo>(ShotTest);
                ProcessingManagerCmd = new DelegateCommand<LocalizationCellInfo>((info) => OpenWindow(info, "ProcessingView"));
                SetLightInfoCmd = new DelegateCommand<LocalizationCellInfo>((info) => OpenWindow(info, "LightConfigView"));
                CalibrationCmd = new DelegateCommand<LocalizationCellInfo>((info) => OpenWindow(info, "CalibrationView"));
                RegionManagerCmd = new DelegateCommand<LocalizationCellInfo>((info) => OpenWindow(info, "RegionManagerView"));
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
                            if (GlobalData.Instance.proInfo.LocalizationCellInfos.Count > 0)
                            {
                                if (GlobalData.Instance.proInfo.LocalizationCellInfos.Remove(info)
                                    && info?.HalconWindowInfo?.Regions != null)
                                {
                                    foreach (var region in info.HalconWindowInfo.Regions)
                                        region?.ImageDiffInfo?.ClearCache();
                                }
                                LightService.ApplyProject(GlobalData.Instance.proInfo);
                            }
                            CellNumCorrect();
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
                CellNumCorrect();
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
                if (freeTcp.IsCalibrating)
                    throw new InvalidOperationException("请先停止自动标定。");
                foreach (var cell in GlobalData.Instance.proInfo.LocalizationCellInfos
                    .Where(c => c.IsRun && c.ProcessInfo.IsModbusTrigger && c.ProcessInfo.IsBnLocateMode))
                    BuildBnRegionOutputs(cell);
                CameraService.OpenProjectCamerasIfNeeded();
                CameraService.EnterTriggerGrabMode();
                freeTcp.StartProduction();
                cts = new CancellationTokenSource();
                var runToken = cts.Token;
                colorMachineByCell.Clear();
                bnCycles.Clear();
                foreach (var info in GlobalData.Instance.proInfo.LocalizationCellInfos)
                {
                    if (info.IsRun)
                    {
                        info.imageQueue = new BlockingCollection<ImageInfo>();
                        Task.Run(async () =>
                        {
                            while (!runToken.IsCancellationRequested)
                            {
                                try
                                {
                                    var ImgInfo = info.imageQueue.Take(runToken);
                                    try
                                    {
                                        bool result = info.Run(ImgInfo);
                                        ResultReturn(ImgInfo, Convert.ToInt32(result));
                                    }
                                    finally
                                    {
                                        try { ImgInfo.Image?.Dispose(); } catch { }
                                        ImgInfo.Image = null;
                                        if (ImgInfo.BnCycle != null)
                                        {
                                            if (runToken.IsCancellationRequested)
                                                ImgInfo.BnCycle.Cancel();
                                            else
                                                ImgInfo.BnCycle.Finish();
                                        }
                                        else
                                            await CompleteColorMachineHandshakeAsync(info, ImgInfo, runToken);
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
                StartModbusTriggerWatch();
                State = "停止运行";
                RaisePropertyChanged(nameof(IsRunning));
                OnUiLog("开始运行");
            }
            catch (Exception e)
            {
                freeTcp.StopProduction();
                CameraService.ExitTriggerGrabMode();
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
                foreach (var cycle in bnCycles.Values)
                    cycle.Cycle.Cancel();
                bnCycles.Clear();
                freeTcp.StopProduction();
                colorMachineByCell.Clear();
                ModbusTcpPool.CloseAll();
                CameraService.ExitTriggerGrabMode();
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

        void StartModbusTriggerWatch()
        {
            var token = cts.Token;
            Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        foreach (var cell in GlobalData.Instance.proInfo.LocalizationCellInfos)
                        {
                            if (token.IsCancellationRequested)
                                break;
                            if (!cell.IsRun || !cell.ProcessInfo.IsModbusTrigger)
                                continue;
                            PollModbusTrigger(cell, token);
                        }
                        await Task.Delay(50, token);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception e)
                    {
                        logger.Info($"Modbus触发: {e.Message}");
                        try { await Task.Delay(1000, token); } catch { }
                    }
                }
                if (token == cts.Token)
                    ModbusTcpPool.CloseAll();
            }, token);
        }

        void PollModbusTrigger(LocalizationCellInfo cell, CancellationToken token)
        {
            if (token.IsCancellationRequested)
                return;
            var process = cell.ProcessInfo;
            if (process.IsBnLocateMode)
            {
                PollBnModbusTrigger(cell, token);
                return;
            }
            var items = GetModbusTriggerItems(cell);
            if (items.Count == 0)
                return;

            string cellKey = ColorMachineKey(cell);
            if (process.IsColorMachineLocateMode && colorMachineByCell.TryGetValue(cellKey, out var handshake))
            {
                TryFinishColorMachineIfGrabFailed(cell, handshake, cellKey);
                return;
            }

            var matchedIds = new List<string>();
            var matchedAddresses = new List<string>();
            foreach (var group in items.GroupBy(t => t.Address, StringComparer.OrdinalIgnoreCase))
            {
                string address = group.Key;
                var read = ModbusTcpPool.ReadInt16(process.ModbusIp, process.ModbusPort, address);
                if (!read.IsSuccess)
                {
                    LogModbusOnce($"{cell.CellName}:read:{address}", $"{cell.CellName} Modbus读取失败 {address}: {read.Message}");
                    ModbusTcpPool.Drop(process.ModbusIp, process.ModbusPort);
                    return;
                }
                var hits = group.Where(t => read.Content == t.Signal).ToList();
                if (hits.Count == 0)
                    continue;
                if (!process.IsColorMachineLocateMode)
                {
                    var write = ModbusTcpPool.WriteInt16(process.ModbusIp, process.ModbusPort, address, 0);
                    if (!write.IsSuccess)
                        logger.Info($"{cell.CellName} Modbus归零失败 {address}: {write.Message}");
                }
                matchedAddresses.Add(address);
                foreach (var hit in hits)
                    matchedIds.Add(hit.Id);
            }
            if (matchedIds.Count == 0)
                return;

            if (process.IsColorMachineLocateMode)
            {
                var hs = new ColorMachineHandshake();
                foreach (var address in matchedAddresses)
                    hs.TriggerAddresses.Add(address);
                colorMachineByCell[cellKey] = hs;
            }
            TriggerFromModbus(cell, matchedIds);
        }

        static List<BnRegionOutput> BuildBnRegionOutputs(LocalizationCellInfo cell)
        {
            var process = cell.ProcessInfo;
            if (string.IsNullOrWhiteSpace(process.ModbusIp))
                throw new InvalidOperationException($"{cell.CellName} BN定位：请设置 PLC IP。");
            short CheckValue(int value, string label, bool nonzero = false)
            {
                if (value < short.MinValue || value > short.MaxValue || (nonzero && value == 0))
                    throw new InvalidOperationException($"{cell.CellName} BN定位：{label}必须是{(nonzero ? "非零的" : "")} Int16 数字。");
                return (short)value;
            }
            var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string CheckAddress(string address, string label)
            {
                if (string.IsNullOrWhiteSpace(address) || !addresses.Add(address.Trim()))
                    throw new InvalidOperationException($"{cell.CellName} BN定位：{label}不能为空，且触发、完成和各区域结果地址不能重复。");
                return address.Trim();
            }
            CheckAddress(process.BnTriggerAddress, "触发地址");
            CheckAddress(process.BnDoneAddress, "完成地址");
            CheckValue(process.BnTriggerValue, "触发值", nonzero: true);
            CheckValue(process.BnDoneValue, "完成值", nonzero: true);
            var outputs = new List<BnRegionOutput>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var region in cell.HalconWindowInfo.Regions.Where(r => r != null && r.IsRun && r.ModeIndex == 2))
            {
                if (string.IsNullOrWhiteSpace(region.RegionKey) || !keys.Add(region.RegionKey))
                    throw new InvalidOperationException($"{cell.CellName} BN定位：模板区域标识不能为空或重复。");
                var match = region.TemplateMatchingInfo;
                outputs.Add(new BnRegionOutput(region.RegionKey, region.Name,
                    CheckAddress(match.BnResultAddress, $"{region.Name}结果地址"),
                    CheckValue(match.BnOkValue, $"{region.Name} OK值"),
                    CheckValue(match.BnNgValue, $"{region.Name} NG值")));
            }
            if (outputs.Count == 0)
                throw new InvalidOperationException($"{cell.CellName} BN定位：至少需要一个启用的模板匹配区域。");
            return outputs;
        }

        bool WriteBnValue(LocalizationCellInfo cell, string ip, int port, string address, short value, CancellationToken token)
        {
            if (token.IsCancellationRequested)
                return false;
            try
            {
                var write = ModbusTcpPool.WriteInt16(ip, port, address, value);
                if (write.IsSuccess)
                {
                    string message = $"{cell.CellName} BN定位输出 {address}={value}";
                    logger.Info(message);
                    OnUiLog(message);
                    return true;
                }
                LogModbusOnce($"{cell.CellName}:bn-write:{address}",
                    $"{cell.CellName} BN定位写入失败 {address}: {write.Message}，等待重试");
                ModbusTcpPool.Drop(ip, port);
            }
            catch (Exception ex)
            {
                LogModbusOnce($"{cell.CellName}:bn-write:{address}", $"{cell.CellName} BN定位写入异常 {address}: {ex.Message}");
            }
            return false;
        }

        void PollBnModbusTrigger(LocalizationCellInfo cell, CancellationToken token)
        {
            if (bnCycles.TryGetValue(cell, out var active))
            {
                if (!active.Dispatched)
                {
                    AdvanceBnTrigger(cell, active, token);
                    return;
                }
                active.Cycle.Retry();
                if (token.IsCancellationRequested)
                    return;
                if (active.Cycle.IsComplete)
                {
                    RemoveBnTrigger(cell, active);
                    OnUiLog($"{cell.CellName} BN定位：全部区域结果及完成信号已写入");
                }
                return;
            }
            var process = cell.ProcessInfo;
            string ip = process.ModbusIp;
            int port = process.ModbusPort;
            string triggerAddress = process.BnTriggerAddress.Trim();
            var read = ModbusTcpPool.ReadInt16(ip, port, triggerAddress);
            if (!read.IsSuccess)
            {
                LogModbusOnce($"{cell.CellName}:bn-read:{triggerAddress}",
                    $"{cell.CellName} BN定位读取触发失败 {triggerAddress}: {read.Message}");
                ModbusTcpPool.Drop(ip, port);
                return;
            }
            if (read.Content != process.BnTriggerValue || token.IsCancellationRequested)
                return;

            var outputs = BuildBnRegionOutputs(cell);
            string doneAddress = process.BnDoneAddress.Trim();
            var cycle = new BnModbusCycle(outputs, doneAddress, (short)process.BnDoneValue,
                (address, value) => WriteBnValue(cell, ip, port, address, value, token));
            var run = new BnTriggerRun
            {
                Cycle = cycle, Ip = ip, Port = port,
                TriggerAddress = triggerAddress, DoneAddress = doneAddress
            };
            // 先记录已收到的触发：PLC 已清零但响应丢失时，仍重试本轮，而不是丢掉任务。
            if (token.IsCancellationRequested || !bnCycles.TryAdd(cell, run))
                return;
            if (token.IsCancellationRequested)
            {
                cycle.Cancel();
                RemoveBnTrigger(cell, run);
                return;
            }
            AdvanceBnTrigger(cell, run, token);
        }

        void RemoveBnTrigger(LocalizationCellInfo cell, BnTriggerRun run)
        {
            ((ICollection<KeyValuePair<LocalizationCellInfo, BnTriggerRun>>)bnCycles)
                .Remove(new KeyValuePair<LocalizationCellInfo, BnTriggerRun>(cell, run));
        }

        void AdvanceBnTrigger(LocalizationCellInfo cell, BnTriggerRun run, CancellationToken token)
        {
            if (token.IsCancellationRequested || run.Dispatched)
                return;
            if (!run.DoneCleared)
            {
                if (!WriteBnValue(cell, run.Ip, run.Port, run.DoneAddress, 0, token))
                    return;
                run.DoneCleared = true;
            }
            if (!WriteBnValue(cell, run.Ip, run.Port, run.TriggerAddress, 0, token)
                || token.IsCancellationRequested)
                return;
            run.Dispatched = true;
            TriggerBnFromModbus(cell, run.Cycle, token);
        }

        void TriggerBnFromModbus(LocalizationCellInfo cell, BnModbusCycle cycle, CancellationToken token)
        {
            try
            {
                Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    HObject image = null;
                    try
                    {
                        if (token.IsCancellationRequested)
                        {
                            cycle.Cancel();
                            return;
                        }
                        image = GrabCellImage(cell);
                        if (image == null)
                            throw new InvalidOperationException("采图失败");
                        if (cell.imageQueue == null || cell.imageQueue.IsAddingCompleted)
                            throw new InvalidOperationException("处理队列未就绪");
                        cell.imageQueue.Add(new ImageInfo
                        {
                            key = ResolveTriggerImageKey(cell),
                            Image = image,
                            imageSource = ImageSource.Modbus,
                            BnCycle = cycle
                        }, token);
                        image = null; // 图像所有权交给处理队列。
                        OnUiLog($"{cell.CellName} BN定位触发：运行全部启用的模板匹配区域");
                    }
                    catch (Exception ex)
                    {
                        logger.Info($"{cell.CellName} BN定位触发失败: {ex.Message}");
                        OnUiLog($"{cell.CellName} BN定位触发失败: {ex.Message}");
                        if (token.IsCancellationRequested)
                            cycle.Cancel();
                        else
                            cycle.Finish(); // 未运行的区域写 NG，之后才允许总完成。
                    }
                    finally
                    {
                        image?.Dispose();
                    }
                });
            }
            catch (Exception ex)
            {
                logger.Info($"{cell.CellName} BN定位派发采图失败: {ex.Message}");
                if (token.IsCancellationRequested)
                    cycle.Cancel();
                else
                    cycle.Finish();
            }
        }

        static List<ModbusTriggerItem> GetModbusTriggerItems(LocalizationCellInfo cell)
        {
            var process = cell.ProcessInfo;
            var list = process.ModbusTriggers?
                .Where(t => t != null && !string.IsNullOrWhiteSpace(t.Address))
                .ToList() ?? new List<ModbusTriggerItem>();
            if (list.Count > 0)
                return list;
            return new List<ModbusTriggerItem>
            {
                new ModbusTriggerItem
                {
                    Address = process.ModbusAddress,
                    Signal = process.ModbusTriggerValue,
                    Id = cell.ImageID ?? ""
                }
            };
        }

        void LogModbusOnce(string key, string message)
        {
            var now = DateTime.Now;
            if (modbusFailLogAt.TryGetValue(key, out var last) && now - last < TimeSpan.FromSeconds(5))
                return;
            modbusFailLogAt[key] = now;
            logger.Info(message);
        }

        void ShotTest(LocalizationCellInfo info)
        {
            try
            {
                var image = GrabCellImage(info);
                if (image == null)
                {
                    MessageBox.Show("采图失败，请先在相机配置中打开并绑定相机");
                    return;
                }
                info.HalconWindowInfo.ShowImage(image);
                image.Dispose();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        HObject GrabCellImage(LocalizationCellInfo cell)
        {
            if (cell?.CameraInfo == null || string.IsNullOrWhiteSpace(cell.CameraInfo.SerialNumber))
                return null;
            return CameraService.Grab(cell.CameraInfo, cell.LightInfo);
        }

        public void Update(CameraFrame frame)
        {
            if (IsRunning || CameraService.IsTriggerGrabMode)
                return;
            if (frame?.Image == null || !frame.Image.IsInitialized())
                return;
            if (!pendingCameraPreviews.TryAdd(frame.SerialNumber, 0))
                return;
            HObject preview = null;
            try
            {
                HOperatorSet.CopyImage(frame.Image, out preview);
                HObject pending = preview;
                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!IsRunning && !CameraService.IsTriggerGrabMode)
                            foreach (var cell in GlobalData.Instance.proInfo.LocalizationCellInfos)
                                if (cell.CameraInfo?.SerialNumber == frame.SerialNumber
                                    && cell.HalconWindowInfo.WindowControlWPF?.HalconWindow != null)
                                    cell.HalconWindowInfo.ShowImage(pending);
                    }
                    catch (Exception ex) { logger.Warn(ex, "相机预览显示失败"); }
                    finally
                    {
                        pending.Dispose();
                        pendingCameraPreviews.TryRemove(frame.SerialNumber, out _);
                    }
                }));
                preview = null;
            }
            catch
            {
                preview?.Dispose();
                pendingCameraPreviews.TryRemove(frame.SerialNumber, out _);
                throw;
            }
        }

        void TriggerFromModbus(LocalizationCellInfo cell, List<string> ids)
        {
            Application.Current.Dispatcher.InvokeAsync(() =>
            {
                int added = 0;
                try
                {
                    HObject img = GrabCellImage(cell);
                    if (img == null)
                    {
                        logger.Info($"{cell.CellName} Modbus触发，采图失败");
                        OnUiLog($"{cell.CellName} 采图失败");
                        FailColorMachineGrab(cell, ids);
                        return;
                    }
                    if (cell.imageQueue == null || cell.imageQueue.IsAddingCompleted)
                    {
                        img.Dispose();
                        FailColorMachineGrab(cell, ids);
                        return;
                    }

                    BeginColorMachineRuns(cell, ids.Count);
                    foreach (var id in ids)
                    {
                        HOperatorSet.CopyImage(img, out HObject copy);
                        string key = string.IsNullOrWhiteSpace(id) ? ResolveTriggerImageKey(cell) : id.Trim();
                        cell.imageQueue.Add(new ImageInfo
                        {
                            key = key,
                            Image = copy,
                            imageSource = ImageSource.Modbus
                        });
                        added++;
                        logger.Info($"{cell.CellName} Modbus触发 ID={key}");
                        OnUiLog($"{cell.CellName} Modbus触发 {key}");
                    }
                    img.Dispose();
                    if (added == 0)
                        FailColorMachineGrab(cell, ids);
                    else
                        BeginColorMachineRuns(cell, added);
                }
                catch (Exception ex)
                {
                    logger.Info($"{cell.CellName} Modbus触发失败: {ex.Message}");
                    if (added == 0)
                        FailColorMachineGrab(cell, ids);
                    else
                        BeginColorMachineRuns(cell, added);
                }
            });
        }

        static string ColorMachineKey(LocalizationCellInfo cell)
        {
            if (!string.IsNullOrWhiteSpace(cell?.CellName))
                return cell.CellName;
            return cell == null ? "" : $"#{cell.GetHashCode()}";
        }

        void FailColorMachineGrab(LocalizationCellInfo cell, List<string> ids)
        {
            if (cell?.ProcessInfo?.IsColorMachineLocateMode != true)
                return;
            if (!colorMachineByCell.TryGetValue(ColorMachineKey(cell), out var hs))
                return;

            var keys = (ids == null || ids.Count == 0)
                ? new List<string> { ResolveTriggerImageKey(cell) }
                : ids.Select(id => string.IsNullOrWhiteSpace(id) ? ResolveTriggerImageKey(cell) : id.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

            var targets = new List<(string Ip, int Port, string Address)>();
            int written = 0;
            foreach (var key in keys)
                written += WriteLocateNgAndCollect(cell, key, targets, matchImageId: true);
            if (written == 0)
                WriteLocateNgAndCollect(cell, null, targets, matchImageId: false);

            lock (hs.Gate)
            {
                hs.GrabFailed = true;
                hs.PendingRuns = 0;
                hs.DoneTargets.AddRange(targets);
            }
            logger.Info($"{cell.CellName} 颜色机定位：采图失败，已写NG完成信号");
            OnUiLog($"{cell.CellName} 采图失败，已写NG");
        }

        void BeginColorMachineRuns(LocalizationCellInfo cell, int count)
        {
            if (cell?.ProcessInfo?.IsColorMachineLocateMode != true)
                return;
            if (!colorMachineByCell.TryGetValue(ColorMachineKey(cell), out var hs))
                return;
            lock (hs.Gate)
                hs.PendingRuns = Math.Max(1, count);
        }

        void TryFinishColorMachineIfGrabFailed(LocalizationCellInfo cell, ColorMachineHandshake hs, string cellKey)
        {
            bool grabFailed;
            int pending;
            lock (hs.Gate)
            {
                grabFailed = hs.GrabFailed;
                pending = hs.PendingRuns;
            }
            if (!grabFailed || pending > 0)
                return;
            if (!AreColorMachineTriggersZero(cell, hs))
                return;
            ClearColorMachineDone(cell, hs);
            colorMachineByCell.TryRemove(cellKey, out _);
            logger.Info($"{cell.CellName} 颜色机定位：采图失败，触发已由PLC归零，完成信号已清零");
        }

        async Task CompleteColorMachineHandshakeAsync(LocalizationCellInfo cell, ImageInfo image, CancellationToken token)
        {
            if (cell?.ProcessInfo?.IsColorMachineLocateMode != true)
                return;
            if (image == null || image.imageSource != ImageSource.Modbus)
                return;
            string cellKey = ColorMachineKey(cell);
            if (!colorMachineByCell.TryGetValue(cellKey, out var hs))
                return;

            bool waitPlc = false;
            lock (hs.Gate)
            {
                CollectLocateDoneTargets(cell, image.key, hs.DoneTargets);
                hs.PendingRuns--;
                if (hs.PendingRuns <= 0)
                    waitPlc = true;
            }
            if (!waitPlc)
                return;

            logger.Info($"{cell.CellName} 颜色机定位：已写完成，等待PLC将触发归零");
            OnUiLog($"{cell.CellName} 等待PLC归零触发");
            bool plcCleared = false;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (AreColorMachineTriggersZero(cell, hs))
                    {
                        plcCleared = true;
                        break;
                    }
                    await Task.Delay(50, token);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (!plcCleared)
                return;

            ClearColorMachineDone(cell, hs);
            colorMachineByCell.TryRemove(cellKey, out _);
        }

        bool AreColorMachineTriggersZero(LocalizationCellInfo cell, ColorMachineHandshake hs)
        {
            var process = cell.ProcessInfo;
            List<string> addresses;
            lock (hs.Gate)
                addresses = hs.TriggerAddresses.ToList();
            if (addresses.Count == 0)
                return true;
            foreach (var address in addresses)
            {
                var read = ModbusTcpPool.ReadInt16(process.ModbusIp, process.ModbusPort, address);
                if (!read.IsSuccess)
                {
                    LogModbusOnce($"{cell.CellName}:handshake:{address}", $"{cell.CellName} 颜色机定位读触发失败 {address}: {read.Message}");
                    return false;
                }
                if (read.Content != 0)
                    return false;
            }
            return true;
        }

        void ClearColorMachineDone(LocalizationCellInfo cell, ColorMachineHandshake hs)
        {
            List<(string Ip, int Port, string Address)> targets;
            lock (hs.Gate)
            {
                targets = hs.DoneTargets
                    .GroupBy(t => $"{t.Ip}:{t.Port}:{t.Address}", StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();
            }
            foreach (var target in targets)
            {
                var write = ModbusTcpPool.WriteInt16(target.Ip, target.Port, target.Address, 0);
                if (write.IsSuccess)
                {
                    logger.Info($"{cell.CellName} 颜色机定位：完成信号已清零 {target.Address}");
                    OnUiLog($"{cell.CellName} 完成信号已清零 {target.Address}");
                }
                else
                    logger.Info($"{cell.CellName} 颜色机定位：完成信号清零失败 {target.Address}: {write.Message}");
            }
        }

        static void CollectLocateDoneTargets(LocalizationCellInfo cell, string key, List<(string Ip, int Port, string Address)> targets)
        {
            WriteLocateNgAndCollect(cell, key, targets, matchImageId: true, writeNg: false);
        }

        static int WriteLocateNgAndCollect(
            LocalizationCellInfo cell,
            string key,
            List<(string Ip, int Port, string Address)> targets,
            bool matchImageId,
            bool writeNg = true)
        {
            int count = 0;
            if (cell?.HalconWindowInfo?.Regions == null || targets == null)
                return 0;
            foreach (var region in cell.HalconWindowInfo.Regions)
            {
                if (region == null || !region.IsRun || region.ModeIndex != 2)
                    continue;
                if (matchImageId && (region.ImageId == null || !region.ImageId.Contains(key)))
                    continue;
                var info = region.TemplateMatchingInfo;
                if (info == null || !info.IsLocateMode)
                    continue;
                if (string.IsNullOrWhiteSpace(info.OutputModbusIp) || string.IsNullOrWhiteSpace(info.OutputDoneAddress))
                    continue;
                targets.Add((info.OutputModbusIp.Trim(), info.OutputModbusPort, info.OutputDoneAddress.Trim()));
                if (writeNg)
                {
                    string log = info.WriteMatchResultToModbus(null, error: true);
                    if (!string.IsNullOrWhiteSpace(log))
                        UiLog.Post($"{region.Name} {log}");
                }
                count++;
            }
            return count;
        }

        static string ResolveTriggerImageKey(LocalizationCellInfo cell)
        {
            if (!string.IsNullOrWhiteSpace(cell.ImageID))
                return cell.ImageID;
            var first = cell.HalconWindowInfo?.Regions?
                .SelectMany(r => r.ImageId ?? Enumerable.Empty<string>())
                .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            return first ?? cell.CellName;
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
                            txinfo.result = ImgInfo.PosePoints ?? new List<PosePointDto>();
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

                case ImageSource.Local:

                    break;

                case ImageSource.Camera:

                    break;

                default:
                    break;
            }
        }

        void CellNumCorrect()
        {
            if (GlobalData.Instance.proInfo.LocalizationCellInfos.Count >= GlobalData.Instance.sysInfo.WindowColNums)
            {
                UniformGridColumnsNum = GlobalData.Instance.sysInfo.WindowColNums;
            }
            else
            {
                UniformGridColumnsNum = GlobalData.Instance.proInfo.LocalizationCellInfos.Count;
            }
        }

        void OpenWindow(LocalizationCellInfo info, string ViewName)
        {
            try
            {
                DialogParameters dialogParameters = new DialogParameters();
                dialogParameters.Add("LocalizationCellInfo", info);
                dialogService.Show(ViewName, dialogParameters, callback =>
                {
                    Application.Current.MainWindow?.Activate();
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void Update(ImageInfo image)
        {
            switch (image.imageSource)
            {
                case ImageSource.TX1:

                    break;

                case ImageSource.TX2:

                    break;

                case ImageSource.Local:

                    break;

                case ImageSource.Camera:

                    break;

                default:
                    break;
            }
            var info = LocalizationCellInfo.Find(image.key);
            if(info != null)
            {
                if ((image.imageSource == ImageSource.TX1 || image.imageSource == ImageSource.TX2)
                    && !info.ProcessInfo.IsTcpTrigger)
                {
                    logger.Info($"{info.CellName} 未开启TCP触发");
                    ResultReturn(image, 2);
                    return;
                }
                info.imageQueue.Add(image);
            }
            else
            {
                logger.Info("未找到对应的窗口！");
                ResultReturn(image, 2);
            }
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
                        AiModel = aiModel,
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
