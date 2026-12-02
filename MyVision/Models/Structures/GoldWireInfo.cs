using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using HalconDotNet;
using OnnxLibary.GoldWire;
using OpenCvSharp;
using Prism.Mvvm;

namespace MyVision.Models.Structures;

public sealed class GoldWireInfo : BindableBase, IDisposable
{
    public const int ToolId = 6;
    readonly object gate = new();
    GoldWireModelLease lease;
    bool disposed;
    string segmentationModelPath = "";
    string forestModelPath = "";
    double segmentationThreshold, ngThreshold;
    int overlap = -1, filterMode, minArea = 100, maxRingSpan = 60;

    public string SegmentationModelPath
    {
        get => segmentationModelPath;
        set
        {
            lock (gate)
                if (SetProperty(ref segmentationModelPath, value ?? ""))
                {
                    ReleaseModels();
                    RaisePropertyChanged(nameof(TileSize));
                }
        }
    }

    public string ForestModelPath
    {
        get => forestModelPath;
        set
        {
            lock (gate)
                if (SetProperty(ref forestModelPath, value ?? ""))
                    ReleaseModels();
        }
    }

    [JsonIgnore]
    public int TileSize
    {
        get
        {
            // Invalid selections can be edited in the parameter panel. Inspect reports the error.
            try { return GoldWireModels.ReadSegmentationSettings(SegmentationModelPath).TileSize; }
            catch (Exception) { return 0; }
        }
    }

    // Zero thresholds and overlap -1 use the defaults of the selected export.
    public double SegmentationThreshold { get => segmentationThreshold; set => SetProperty(ref segmentationThreshold, value); }
    public double NgThreshold { get => ngThreshold; set => SetProperty(ref ngThreshold, value); }
    public int Overlap { get => overlap; set => SetProperty(ref overlap, value); }
    public int FilterMode { get => filterMode; set => SetProperty(ref filterMode, value); }
    public int MinArea { get => minArea; set => SetProperty(ref minArea, value); }
    public int MaxRingSpan { get => maxRingSpan; set => SetProperty(ref maxRingSpan, value); }

    public void LoadModels()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            lease ??= GoldWireModelLease.Acquire(SegmentationModelPath, ForestModelPath);
        }
    }

    public void ReleaseModels()
    {
        lock (gate)
        {
            lease?.Dispose();
            lease = null;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            ReleaseModels();
        }
    }

    public GoldWireInspectionResult Inspect(HObject image)
    {
        if (image == null || !image.IsInitialized())
            throw new InvalidDataException("金线检测没有有效图像。");
        HOperatorSet.GetImageType(image, out HTuple pixelType);
        using (pixelType)
            if (pixelType.Length != 1 || pixelType.S != "byte")
                throw new InvalidDataException("金线检测需要 8 位灰度或 RGB 图像。");
        HOperatorSet.CountChannels(image, out HTuple channels);
        using (channels)
            if (channels.I is not (1 or 3))
                throw new InvalidDataException("金线检测需要单通道灰度图或三通道 RGB 图。");

        using var bgr = DeepLearningInfo.HObjectToBgrMat(image);
        using var domain = GetDomainMask(image, bgr.Width, bgr.Height);
        if (domain != null)
        {
            using var outside = new Mat();
            Cv2.BitwiseNot(domain, outside);
            bgr.SetTo(Scalar.All(114), outside);
        }

        double foreground = SegmentationThreshold, ng = NgThreshold;
        int tileOverlap = Overlap;
        var filter = (GoldWireFilterMode)FilterMode;
        int area = MinArea, ring = MaxRingSpan;
        if (!double.IsFinite(foreground) || foreground < 0 || foreground > 1 ||
            !double.IsFinite(ng) || ng < 0 || ng > 1)
            throw new InvalidDataException("金线检测阈值须在 0 到 1 之间，0 表示采用模型阈值。");
        if (tileOverlap < -1 || !Enum.IsDefined(filter) || area < 0 || ring < 0)
            throw new InvalidDataException("金线检测的切片重叠或小斑过滤参数无效。");

        using var inspection = RentForInspection();
        var models = inspection.Models;
        Mat mask = models.Segment(bgr, foreground == 0 ? null : foreground, tileOverlap == -1 ? null : tileOverlap);
        GoldWireComponentBatch batch = null;
        try
        {
            // Clip before computing connected components, so excluded pixels can't join wires.
            if (domain != null)
                Cv2.BitwiseAnd(mask, domain, mask);
            batch = GoldWireComponents.Extract(mask, filter, area, ring);
            double[] scores = models.Score(batch.Features);
            return new GoldWireInspectionResult(mask, batch, scores, ng == 0 ? models.NgThreshold : ng);
        }
        catch
        {
            batch?.Dispose();
            mask.Dispose();
            throw;
        }
    }

    GoldWireModelLease RentForInspection()
    {
        lock (gate)
        {
            LoadModels();
            return lease.Retain();
        }
    }

    static Mat GetDomainMask(HObject image, int width, int height)
    {
        HOperatorSet.GetDomain(image, out HObject domain);
        using (domain)
        {
            HOperatorSet.AreaCenter(domain, out HTuple area, out HTuple row, out HTuple col);
            using (area) using (row) using (col)
                if (area.Length == 1 && area.D == (long)width * height)
                    return null;
            HOperatorSet.RegionToBin(domain, out HObject binary, 255, 0, width, height);
            using (binary)
            {
                HOperatorSet.GetImagePointer1(binary, out HTuple pointer, out HTuple type, out HTuple w, out HTuple h);
                using (pointer) using (type) using (w) using (h)
                using (var view = new Mat(height, width, MatType.CV_8UC1, pointer.IP))
                    return view.Clone();
            }
        }
    }
}

// The same exported network may be used in many work regions or mirror windows.
// An in-flight inspection holds its own lease, so changing the tool can release the region's
// lease immediately without closing sessions underneath the worker thread.
internal sealed class GoldWireModelLease : IDisposable
{
    sealed class Entry((string Segment, string Forest) key, GoldWireModels models)
    {
        public readonly (string Segment, string Forest) Key = key;
        public readonly GoldWireModels Models = models;
        public int References;
    }

    static readonly object gate = new();
    static readonly Dictionary<(string Segment, string Forest), Entry> entries = new();
    Entry entry;
    public GoldWireModels Models => entry.Models;

    GoldWireModelLease(Entry entry)
    {
        this.entry = entry;
        entry.References++;
    }

    public static GoldWireModelLease Acquire(string segment, string forest)
    {
        static string Key(string path, string fallback) =>
            Path.GetFullPath(string.IsNullOrWhiteSpace(path) ? fallback : path, AppContext.BaseDirectory).ToUpperInvariant();
        var key = (Key(segment, "Assets/GoldWire/hrnet/hrnet.onnx"), Key(forest, "Assets/GoldWire/forest/wire_rf.onnx"));
        lock (gate)
        {
            if (!entries.TryGetValue(key, out var existing))
                entries[key] = existing = new Entry(key, new GoldWireModels(segment, forest));
            return new GoldWireModelLease(existing);
        }
    }

    public GoldWireModelLease Retain()
    {
        lock (gate) return new GoldWireModelLease(entry ?? throw new ObjectDisposedException(nameof(GoldWireModelLease)));
    }

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    ~GoldWireModelLease() => Release();

    void Release()
    {
        lock (gate)
        {
            if (entry == null) return;
            var previous = entry;
            entry = null;
            if (--previous.References == 0)
            {
                entries.Remove(previous.Key);
                previous.Models.Dispose();
            }
        }
    }
}
