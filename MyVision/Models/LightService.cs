using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MyVision.Models.Structures;

namespace MyVision.Models;

/// <summary>串口操作和采图共用锁，避免并发采图或改配置提前关灯。</summary>
public static class LightService
{
    static readonly object gate = new();
    static readonly Dictionary<string, LightInfo> active = new(StringComparer.OrdinalIgnoreCase);
    static bool stopping;
    static Action<LightInfo, bool> write = (light, on) => light.Send(on);

    public static void Startup()
    {
        try
        {
            var lights = MyLibrary0.JsonConfig.Read<List<LightInfo>>("LightStartup") ?? new();
            ApplyLights(lights);
        }
        catch (Exception ex) { UiLog.Post("恢复光源失败：" + ex.Message); }
    }


    public static bool ApplyProject(ProInfo project)
    {
        var lights = project.LocalizationCellInfos.Select(c => c.LightInfo).Where(l => l?.IsLight == true).Select(l => l.Copy()).ToList();
        bool applied = ApplyLights(lights);
        return SaveStartup(project) && applied;
    }

    public static bool SaveStartup(ProInfo project)
    {
        try
        {
            var lights = project.LocalizationCellInfos.Select(c => c.LightInfo).Where(l => l?.IsLight == true).Select(l => l.Copy()).ToList();
            MyLibrary0.JsonConfig.SaveAtomic(lights, "LightStartup");
            return true;
        }
        catch (Exception ex) { UiLog.Post("保存启动光源配置失败：" + ex.Message); return false; }
    }

    public static void UpdateLight(LightInfo previous, LightInfo settings, bool preview)
    {
        lock (gate)
        {
            if (stopping) return;
            if (settings.IsLight) settings.Validate();
            string previousPort = previous?.LightPort ?? "";
            if (active.TryGetValue(previousPort, out var old)
                && (!settings.IsLight || !string.Equals(previousPort, settings.LightPort, StringComparison.OrdinalIgnoreCase)
                    || old.TypeIndex != settings.TypeIndex || old.Baud != settings.Baud || old.Data != settings.Data
                    || old.Parity != settings.Parity || old.StopBits != settings.StopBits))
            {
                write(old, false);
                active.Remove(previousPort);
            }
            if (!settings.IsLight) return;
            active[settings.LightPort] = settings.Copy();
            write(settings, preview || settings.ModeIndex == 0);
        }
    }

    static bool ApplyLights(List<LightInfo> lights)
    {
        lock (gate)
        {
            if (stopping) return false;
            bool success = TurnOffAll();
            if (!success) return false;
            if (lights.GroupBy(l => l.LightPort.Trim(), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            {
                UiLog.Post("光源配置冲突：同一串口在多个窗口启用，未点亮。请修改光源设置。");
                return false;
            }
            foreach (var light in lights)
            {
                try
                {
                    light.Validate();
                    active[light.LightPort] = light.Copy();
                    write(light, light.ModeIndex == 0);
                }
                catch (Exception ex) { success = false; UiLog.Post("光源初始化失败：" + ex.Message); }
            }
            return success;
        }
    }

    public static void ValidateProject(ProInfo project)
    {
        var lights = project.LocalizationCellInfos.Select(c => c.LightInfo).Where(l => l?.IsLight == true).ToList();
        foreach (var light in lights) light.Validate();
        if (lights.GroupBy(l => l.LightPort.Trim(), StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            throw new InvalidOperationException("同一光源串口只能由一个窗口启用，请先关闭其他窗口的光源使能。");
    }

    public static LightInfo ForCamera(string sn) => GlobalData.Instance.proInfo.LocalizationCellInfos
        .FirstOrDefault(c => c.LightInfo?.IsLight == true && (c.CameraInfo?.SerialNumber == sn
            || c.HalconWindowInfo.Regions.Any(r => r.TemplateMatchingInfo?.AutoCalibration?.Camera?.SerialNumber == sn)))?.LightInfo;

    public static T Capture<T>(LightInfo light, Func<T> capture)
    {
        lock (gate)
        {
            if (stopping) throw new InvalidOperationException("软件正在关闭，已停止采图。");
            if (light?.IsLight != true) return capture();
            var settings = light.Copy();
            settings.Validate();
            active[settings.LightPort] = settings;
            bool pulse = settings.ModeIndex == 1;
            bool captureFailed = false;
            T result = default;
            try
            {
                write(settings, true);
                if (settings.SettleMilliseconds > 0) Thread.Sleep(settings.SettleMilliseconds);
                return result = capture();
            }
            catch { captureFailed = true; throw; }
            finally
            {
                if (pulse)
                {
                    try { write(settings, false); }
                    catch (Exception ex)
                    {
                        UiLog.Post("拍照后关灯失败：" + ex.Message);
                        if (!captureFailed)
                        {
                            (result as IDisposable)?.Dispose();
                            throw new InvalidOperationException("拍照后关灯失败，请检查光源串口。", ex);
                        }
                    }
                }
            }
        }
    }

    static bool TurnOffAll()
    {
        bool success = true;
        foreach (var pair in active.ToArray())
        {
            try { write(pair.Value, false); active.Remove(pair.Key); }
            catch (Exception ex) { success = false; UiLog.Post("关灯失败：" + ex.Message); }
        }
        return success;
    }

    public static void Shutdown()
    {
        lock (gate) { stopping = true; TurnOffAll(); }
    }
}
