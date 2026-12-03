using HalconDotNet;
using MyVision.Models.Guangxun;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace MyVision.Models.Structures;

/// <summary>各区域配方只持久化设置，切换工件时按需载入现场模型。</summary>
public sealed class GuangxunToolInfo : BindableBase, IDisposable
{
    public const int Padim = 7, PatchCore = 8, Difference = 9, Components = 10;
    public static bool Supports(int mode) => mode is Padim or PatchCore or Difference or Components;
    public static string DefaultProfile(int mode) => mode switch
    {
        Padim => "tia",
        PatchCore => "geliqi",
        Difference => "guiguang_diff",
        Components => "AN1",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    string packagePath = "", profile = "";
    double? threshold, pct, minArea, maxAspect;
    int? openK;
    int minInliers = 12, silverArea = 200;
    double pdMinScore = 0.5;
    public string PackagePath { get => packagePath; set => SetProperty(ref packagePath, value ?? ""); }
    public string Profile { get => profile; set => SetProperty(ref profile, value ?? ""); }
    public double? Threshold { get => threshold; set => SetProperty(ref threshold, value); }
    public int MinInliers { get => minInliers; set => SetProperty(ref minInliers, value); }
    public double PdMinScore { get => pdMinScore; set => SetProperty(ref pdMinScore, value); }
    public double? Pct { get => pct; set => SetProperty(ref pct, value); }
    public double? MinArea { get => minArea; set => SetProperty(ref minArea, value); }
    public int? OpenK { get => openK; set => SetProperty(ref openK, value); }
    public double? MaxAspect { get => maxAspect; set => SetProperty(ref maxAspect, value); }
    public int SilverArea { get => silverArea; set => SetProperty(ref silverArea, value); }

    readonly object gate = new();
    Session session;
    bool disposed;
    static readonly Dictionary<(int Mode, string Profile, string Path, long Version), Session> sessions = new();

    string Selected(int mode)
    {
        string name = string.IsNullOrWhiteSpace(Profile) ? DefaultProfile(mode) : Profile;
        bool valid = mode switch
        {
            Padim => name is "tia" or "guiguang_padim",
            PatchCore => name is "geliqi" or "bmjsz" or "toujing" or "pd" or "cocjiban",
            Difference => name == "guiguang_diff",
            Components => name is "AN1" or "AN2" or "AN3" or "DIANQIYUANJIAN1" or "DIANQIYUANJIAN2",
            _ => false
        };
        return valid ? name : throw new InvalidDataException("工件类型与当前工具不匹配。");
    }

    static IGuangxunModel Open(int mode, string name, string path) => mode switch
    {
        Padim or PatchCore => new NativeAnomalyModel(mode, name, path),
        Difference => new NativeDifferenceModel(path),
        Components => new NativeComponentModel(name, path),
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    sealed class Session
    {
        internal (int Mode, string Profile, string Path, long Version) Key;
        internal IGuangxunModel Model;
        internal int Users;
    }

    Session Acquire(int mode, bool reload)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        string name = Selected(mode), path = PackagePath.Trim();
        if (path.Length == 0 && mode == Components && name == "AN1") path = Path.Combine("Assets", "Guangxun", "Templates", "AN1_v8.npz");
        if (path.Length == 0) throw new InvalidDataException("请先选择模型或模板包。");
        path = Path.GetFullPath(path, AppContext.BaseDirectory);
        if (!reload && session != null && session.Key.Mode == mode && session.Key.Profile == name &&
            StringComparer.OrdinalIgnoreCase.Equals(session.Key.Path, path)) return session;
        long version;
        if (mode == Components)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("找不到元件模板。", path);
            version = File.GetLastWriteTimeUtc(path).Ticks;
            string silver = Path.ChangeExtension(path, ".silver.npz");
            if (File.Exists(silver)) version ^= File.GetLastWriteTimeUtc(silver).Ticks;
        }
        else
        {
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException("找不到模型包：" + path);
            version = Directory.EnumerateFiles(path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .Aggregate(17L, (v, p) => unchecked(v * 31 + File.GetLastWriteTimeUtc(p).Ticks));
        }
        var key = (mode, name, path.ToUpperInvariant(), version);
        lock (sessions)
        {
            if (session?.Key == key) return session;
            ReleaseModels();
            if (!sessions.TryGetValue(key, out var next))
                sessions[key] = next = new Session { Key = key, Model = Open(mode, name, path) };
            next.Users++; return session = next;
        }
    }

    public void LoadModel(int mode) { lock (gate) Acquire(mode, true); }
    public GuangxunInspectionResult Inspect(int mode, HObject image)
    {
        HOperatorSet.GetImageType(image, out var pixelType);
        using (pixelType) if (pixelType.Length != 1 || pixelType.S != "byte") throw new InvalidDataException("光讯检测需要 8 位图像。");
        HOperatorSet.CountChannels(image, out var channels);
        using (channels) if (channels.I is not (1 or 3)) throw new InvalidDataException("光讯检测需要灰度或 RGB 图像。");
        lock (gate)
        {
            var active = Acquire(mode, false);
            lock (active) return active.Model.Inspect(image, this);
        }
    }

    public string Build(int mode, GuangxunBuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.OutputPath)) throw new InvalidDataException("请选择模型输出位置。");
        string name = Selected(mode), dest = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.OutputPath));
        string parent = Path.GetDirectoryName(dest) ?? throw new InvalidDataException("输出路径不能为磁盘根目录。");
        bool file = mode == Components;
        if (file && !dest.EndsWith(".npz", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("元件模板使用 .npz 扩展名。");
        if (File.Exists(dest) || (Directory.Exists(dest) && (file || Directory.EnumerateFileSystemEntries(dest).Any())))
            throw new IOException("输出位置已有文件，请选择新的模板名称或空目录。");
        Directory.CreateDirectory(parent);
        string stage = Path.Combine(parent, ".gx-build-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            string staged = file ? Path.Combine(stage, Path.GetFileName(dest)) : stage;
            var pending = request with { OutputPath = staged };
            switch (mode)
            {
                case Padim: case PatchCore: NativeAnomalyModel.Build(mode, name, pending, this); break;
                case Difference: NativeDifferenceModel.Build(pending, this); break;
                case Components: NativeComponentModel.Build(name, pending, this); break;
            }
            using (Open(mode, name, staged)) { }
            if (file)
            {
                if (File.Exists(Path.ChangeExtension(dest, ".silver.npz")))
                    throw new IOException("输出位置存在同名银胶标定，请选择新的元件模板名称。");
                File.Move(staged, dest);
            }
            else
            {
                if (Directory.Exists(dest)) Directory.Delete(dest, false);
                Directory.Move(stage, dest);
            }
            return dest;
        }
        finally
        {
            if (Directory.Exists(stage) && Path.GetDirectoryName(Path.GetFullPath(stage)) == parent)
                Directory.Delete(stage, true);
        }
    }

    public void ReleaseModels()
    {
        lock (gate) lock (sessions)
        {
            if (session == null) return;
            if (--session.Users == 0) { sessions.Remove(session.Key); session.Model.Dispose(); }
            session = null;
        }
    }
    public void Dispose() { lock (gate) { disposed = true; ReleaseModels(); } }
}
