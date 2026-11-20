using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Services.Dialogs;
using System;
using System.ComponentModel;
using System.Windows.Threading;

namespace MyVision.WorkDialogViewModel;

public class LightConfigViewModel : BaseDialogViewModel
{
    LocalizationCellInfo cell;
    readonly DispatcherTimer sendTimer;
    string lastError;
    LightInfo lightInfo = new();
    public LightInfo LightInfo { get => lightInfo; set => SetProperty(ref lightInfo, value); }

    public LightConfigViewModel()
    {
        Title = "灯光控制";
        // 固定间隔合并高频变化，拖动过程中持续发送，停止拖动后发出最后一个值。
        sendTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        sendTimer.Tick += (_, _) => { sendTimer.Stop(); ApplyCurrent(preview: true, save: false); };
    }

    void OnSettingChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LightInfo.IsLight) || e.PropertyName == nameof(LightInfo.LightPorts)) return;
        if (!sendTimer.IsEnabled) sendTimer.Start();
    }

    void ApplyCurrent(bool preview, bool save)
    {
        if (cell == null || !GlobalData.Instance.proInfo.LocalizationCellInfos.Contains(cell)) return;
        var previous = cell.LightInfo;
        var settings = LightInfo.Copy();
        settings.IsLight = !string.IsNullOrWhiteSpace(settings.LightPort);
        cell.LightInfo = settings;
        try
        {
            LightService.ValidateProject(GlobalData.Instance.proInfo);
            LightService.UpdateLight(previous, settings, preview);
            LightInfo.IsLight = settings.IsLight;
            lastError = null;
        }
        catch (Exception ex)
        {
            if (!save) cell.LightInfo = previous;
            if (lastError != ex.Message) UiLog.Post("灯光控制：" + ex.Message);
            lastError = ex.Message;
        }
        if (save)
        {
            GlobalData.Instance.Save();
            LightService.SaveStartup(GlobalData.Instance.proInfo);
        }
    }

    public override void OnDialogOpened(IDialogParameters parameters)
    {
        sendTimer.Stop();
        LightInfo.PropertyChanged -= OnSettingChanged;
        cell = parameters.GetValue<LocalizationCellInfo>("LocalizationCellInfo");
        LightInfo = cell.LightInfo.Copy();
        try { LightInfo.init(); }
        catch (Exception ex) { UiLog.Post("获取光源串口失败：" + ex.Message); }
        LightInfo.PropertyChanged += OnSettingChanged;
    }

    public override void OnDialogClosed()
    {
        sendTimer.Stop();
        LightInfo.PropertyChanged -= OnSettingChanged;
        ApplyCurrent(preview: false, save: true);
    }
}
