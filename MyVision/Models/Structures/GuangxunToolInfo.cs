using HalconDotNet;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace MyVision.Models.Structures;

/// <summary>各区域配方只持久化设置，切换工件时按需载入现场模型。</summary>
public sealed class GuangxunToolInfo : BindableBase, IDisposable
{
    public const int Padim = 7, PatchCore = 8, Difference = 9, Components = 10;
    public static bool Supports(int mode) => mode is Padim or PatchCore or Difference or Components;
    public static string DefaultProfile(int mode) => mode switch
    {
        Padim => "tia", PatchCore => "geliqi", Difference => "guiguang_diff", Components => "AN1",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    string packagePath = "", pythonPath = "", profile = "";
    double? threshold, pct, minArea, maxAspect;
    int? openK;
    int minInliers = 12, silverArea = 200;
    double pdMinScore = 0.5;
    public string PackagePath { get => packagePath; set => SetProperty(ref packagePath, value ?? ""); }
    public string PythonPath { get => pythonPath; set => SetProperty(ref pythonPath, value ?? ""); }
    public string Profile { get => profile; set => SetProperty(ref profile, value ?? ""); }
    public double? Threshold { get => threshold; set => SetProperty(ref threshold, value); }
    public int MinInliers { get => minInliers; set => SetProperty(ref minInliers, value); }
    public double PdMinScore { get => pdMinScore; set => SetProperty(ref pdMinScore, value); }
    public double? Pct { get => pct; set => SetProperty(ref pct, value); }
    public double? MinArea { get => minArea; set => SetProperty(ref minArea, value); }
    public int? OpenK { get => openK; set => SetProperty(ref openK, value); }
    public double? MaxAspect { get => maxAspect; set => SetProperty(ref maxAspect, value); }
    public int SilverArea { get => silverArea; set => SetProperty(ref silverArea, value); }

    static readonly string assets = Path.Combine(AppContext.BaseDirectory, "Assets", "Guangxun");
    readonly object gate = new();
    GuangxunModelSession session;
    bool disposed;

    object Settings(int mode, out string path)
    {
        string selected = string.IsNullOrEmpty(Profile) ? DefaultProfile(mode) : Profile;
        string kind = mode switch
        {
            Padim when selected is "tia" or "guiguang_padim" => "padim",
            PatchCore when selected is "geliqi" or "bmjsz" or "toujing" or "pd" or "cocjiban" => "patchcore",
            Difference when selected == "guiguang_diff" => "diff",
            Components when selected is "AN1" or "AN2" or "AN3" or "DIANQIYUANJIAN1" or "DIANQIYUANJIAN2" => "components",
            _ => throw new InvalidDataException("工件类型与当前工具不匹配。")
        };
        path = PackagePath.Trim();
        if (path.Length == 0 && mode == Components && selected == "AN1")
            path = Path.Combine(assets, "studio", "templates", "AN1_v8.npz");
        if (path.Length == 0) throw new InvalidDataException("请先选择该工件的模型或模板包。");
        path = Path.GetFullPath(path, AppContext.BaseDirectory);
        if (mode == Components ? !File.Exists(path) : !Directory.Exists(path))
            throw new FileNotFoundException("找不到所选模型或模板包：" + path);
        return new
        {
            kind, profile = selected, package_path = path, threshold = Threshold, min_inliers = MinInliers,
            pd_min_score = PdMinScore, pct = Pct, min_area = MinArea, open_k = OpenK,
            max_aspect = MaxAspect, silver_area = SilverArea
        };
    }

    public GuangxunInspectionResult Inspect(int mode, HObject image)
    {
        var settings = Settings(mode, out string path);
        HOperatorSet.GetImageType(image, out var pixelType);
        using (pixelType)
            if (pixelType.Length != 1 || pixelType.S != "byte")
                throw new InvalidDataException("光讯检测需要 8 位灰度或 RGB 图。");
        HOperatorSet.CountChannels(image, out var channels);
        using (channels)
            if (channels.I is not (1 or 3))
                throw new InvalidDataException("光讯检测需要单通道灰度或三通道 RGB 图。");
        string imagePath = Path.Combine(Path.GetTempPath(), $"myvision-gx-{Guid.NewGuid():N}.png");
        try
        {
            HOperatorSet.WriteImage(image, "png", 0, imagePath);
            return Request(mode, path, new { op = "inspect", settings, image = imagePath });
        }
        finally { File.Delete(imagePath); }
    }

    public void LoadModel(int mode)
    {
        var settings = Settings(mode, out string path);
        Request(mode, path, new { op = "load", settings });
    }

    GuangxunInspectionResult Request(int mode, string path, object request)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var key = (ResolvePython(mode), mode, Profile, path.ToUpperInvariant());
            if (session == null || session.Key != key)
            {
                session?.Release();
                session = GuangxunModelSession.Acquire(key);
            }
            return session.Request(request);
        }
    }

    public void ReleaseModels()
    {
        lock (gate) { session?.Release(); session = null; }
    }

    public void Dispose()
    {
        lock (gate) { disposed = true; ReleaseModels(); }
    }

    public void OpenStudio(int mode, string selectedProfile)
    {
        var info = StartInfo(ResolvePython(mode));
        info.ArgumentList.Add("--studio");
        info.ArgumentList.Add(string.IsNullOrWhiteSpace(selectedProfile) ? DefaultProfile(mode) : selectedProfile);
        using var process = Process.Start(info);
    }

    internal static ProcessStartInfo StartInfo(string python)
    {
        string script = Path.Combine(assets, "gx_worker.py");
        if (!File.Exists(script)) throw new FileNotFoundException("缺少光讯检测程序：" + script);
        var info = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = assets };
        info.ArgumentList.Add("-B");
        info.ArgumentList.Add("-u");
        info.ArgumentList.Add(script);
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONUTF8"] = "1";
        string dir = Path.GetDirectoryName(python);
        info.Environment["PATH"] = string.Join(Path.PathSeparator, dir, Path.Combine(dir, "Library", "bin"),
            Path.Combine(dir, "Scripts"), Environment.GetEnvironmentVariable("PATH"));
        var cache = Environment.GetEnvironmentVariable("MYVISION_GUANGXUN_CACHE") ?? Path.Combine(assets, "studio", "model_cache");
        if (Directory.Exists(Path.Combine(cache, "hf")))
            info.Environment["HF_HOME"] = Path.Combine(cache, "hf");
        if (Directory.Exists(Path.Combine(cache, "torch")))
            info.Environment["TORCH_HOME"] = Path.Combine(cache, "torch");
        return info;
    }

    string locatedPython, lastPreference;
    bool lastDeep;
    string ResolvePython(int mode)
    {
        string preference = string.IsNullOrWhiteSpace(PythonPath)
            ? Environment.GetEnvironmentVariable("MYVISION_GUANGXUN_PYTHON") : PythonPath.Trim();
        bool deep = mode is PatchCore or Padim;
        if (locatedPython != null && lastPreference == preference && lastDeep == deep && File.Exists(locatedPython))
            return locatedPython;
        string found;
        if (!string.IsNullOrWhiteSpace(preference))
        {
            found = Path.GetFullPath(preference, AppContext.BaseDirectory);
            if (!File.Exists(found)) throw new FileNotFoundException("找不到指定的 Python：" + found);
        }
        else
        {
            var dirs = new List<string> { Path.Combine(assets, "python"), Environment.GetEnvironmentVariable("VIRTUAL_ENV"),
                Environment.GetEnvironmentVariable("CONDA_PREFIX") };
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
            string envList = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".conda", "environments.txt");
            if (File.Exists(envList)) dirs.AddRange(File.ReadAllLines(envList));
            found = dirs.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim().Trim('"'))
                .Where(d => File.Exists(Path.Combine(d, "python.exe")) && Directory.Exists(Path.Combine(d, "Lib", "site-packages", "cv2"))
                    && (!deep || Directory.Exists(Path.Combine(d, "Lib", "site-packages", "anomalib"))))
                .Select(d => Path.Combine(d, "python.exe")).FirstOrDefault();
            if (found == null)
                throw new FileNotFoundException(deep ? "请选择安装了 anomalib 2.4.1、PyTorch 和 OpenCV 的 python.exe。"
                    : "请选择安装了 NumPy、OpenCV 和 Pillow 的 python.exe。");
        }
        lastPreference = preference;
        lastDeep = deep;
        return locatedPython = found;
    }
}

/// <summary>同一视图的多个检测区复用模型和显存；每次推理仍传自己的阈值。</summary>
internal sealed class GuangxunModelSession
{
    internal (string Python, int Mode, string Profile, string Package) Key { get; }
    static readonly Dictionary<(string, int, string, string), GuangxunModelSession> sessions = new();
    readonly object io = new();
    int users;
    GuangxunWorker worker;

    GuangxunModelSession((string, int, string, string) key) => Key = key;

    public static GuangxunModelSession Acquire((string, int, string, string) key)
    {
        lock (sessions)
        {
            if (!sessions.TryGetValue(key, out var entry)) sessions[key] = entry = new(key);
            entry.users++;
            return entry;
        }
    }

    public void Release()
    {
        lock (sessions)
        {
            if (--users != 0) return;
            sessions.Remove(Key);
        }
        lock (io) { worker?.Dispose(); worker = null; }
    }

    public GuangxunInspectionResult Request(object request)
    {
        lock (io)
        {
            if (worker == null || !worker.IsRunning)
            {
                worker?.Dispose();
                worker = null;
                worker = new GuangxunWorker(GuangxunToolInfo.StartInfo(Key.Python));
            }
            try { return worker.Request(request); }
            catch (Exception ex) when (ex is IOException or TimeoutException or JsonException)
            {
                worker.Dispose();
                worker = null;
                throw;
            }
        }
    }
}

internal sealed class GuangxunWorker : IDisposable
{
    readonly Process process;
    readonly StringBuilder errors = new();
    public bool IsRunning => !process.HasExited;

    public GuangxunWorker(ProcessStartInfo info)
    {
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.StandardInputEncoding = new UTF8Encoding(false);
        info.StandardOutputEncoding = info.StandardErrorEncoding = Encoding.UTF8;
        process = new Process { StartInfo = info };
        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            lock (errors)
            {
                errors.AppendLine(e.Data);
                if (errors.Length > 4096) errors.Remove(0, errors.Length - 4096);
            }
        };
        try { process.Start(); process.BeginErrorReadLine(); }
        catch { process.Dispose(); throw; }
    }

    public GuangxunInspectionResult Request(object request)
    {
        process.StandardInput.WriteLine(JsonSerializer.Serialize(request));
        process.StandardInput.Flush();
        string line;
        try { line = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(5)).GetAwaiter().GetResult(); }
        catch (TimeoutException) { throw new TimeoutException("光讯检测进程在五分钟内未响应。"); }
        if (line == null)
        {
            lock (errors) throw new EndOfStreamException("光讯检测进程已退出。" + errors.ToString().Trim());
        }
        using var json = JsonDocument.Parse(line);
        if (json.RootElement.TryGetProperty("error", out var error))
            throw new InvalidOperationException(error.GetString());
        return GuangxunInspectionResult.Read(json.RootElement.GetProperty("result"));
    }

    public void Dispose()
    {
        try
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { /* The worker may already have closed its end of the pipe. */ }
            if (!process.HasExited && !process.WaitForExit(200))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
            }
        }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }
}
