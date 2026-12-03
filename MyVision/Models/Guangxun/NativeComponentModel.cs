using HalconDotNet;
using MyVision.Models.Structures;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Windows;

namespace MyVision.Models.Guangxun;

internal sealed partial class NativeComponentModel : IGuangxunModel
{
    const string OriginalFormat = "bmdianqiyuanjian-v8-1", BoardFormat = "bmdianqiyuanjian-board-v1";
    static readonly string[] Views = { "AN1", "AN2", "AN3", "DIANQIYUANJIAN1", "DIANQIYUANJIAN2" };
    readonly string view;
    readonly HObject reference;
    readonly ComponentFrame referencePixels;
    readonly Layout layout;
    readonly Sample[] samples;
    readonly NativeComponentSilver silver;
    sealed record Sample(ComponentBox Box, float[] Gray, float[] Green, double[] Median, double[] Scale);
    sealed record Layout(double[] Matrix, int W, int H);

    public NativeComponentModel(string profile, string packagePath)
    {
        ValidateView(profile);
        using var zip = ZipFile.OpenRead(packagePath);
        using var json = JsonDocument.Parse(NativeNumpy.Read(zip, "manifest").Text());
        var meta = json.RootElement;
        if (meta.GetProperty("view").GetString() != profile) throw new InvalidDataException($"请选择 {profile} 视图的模板");
        view = profile;
        string format = meta.GetProperty("format").GetString();
        if (format is not (OriginalFormat or BoardFormat)) throw new InvalidDataException("未知元件模板版本");
        var encoded = NativeNumpy.Read(zip, "reference");
        if (encoded.Descriptor != "|u1" || encoded.Shape.Length != 1) throw new InvalidDataException("无效元件模板参考图");
        reference = DecodePng(encoded.Data);
        try
        {
            referencePixels = new(reference);
            layout = BoardLayout(format == BoardFormat ? Points(meta.GetProperty("marks")) : Array.Empty<Point>(), referencePixels.W, referencePixels.H);
            var stats = meta.GetProperty("stats");
            var ids = new HashSet<string>();
            samples = meta.GetProperty("boxes").EnumerateArray().Select(r =>
            {
                string id = r.GetProperty("roi_id").GetString();
                if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) throw new InvalidDataException("元件编号为空或重复");
                int[] v = r.GetProperty("box").EnumerateArray().Select(x => x.GetInt32()).ToArray();
                if (v.Length != 4) throw new InvalidDataException($"元件 {id} 的检测框格式错误");
                var box = new ComponentBox(id, v[0], v[1], v[2], v[3], r.TryGetProperty("rule", out var rule) ? rule.GetString() : null);
                CheckBox(box, layout);
                var s = stats.GetProperty(id);
                double[] GetStat(string name)
                {
                    var values = ComponentFeatures.Keys.Select(k => s.GetProperty(k).GetProperty(name).GetDouble()).ToArray();
                    if (values.Any(v => !double.IsFinite(v) || name == "scale" && v <= 0))
                        throw new InvalidDataException($"元件 {id} 的正常范围无效");
                    return values;
                }
                float[] ReadBody(string key)
                {
                    var a = NativeNumpy.Read(zip, key + id);
                    if (!a.Shape.SequenceEqual(new[] { box.Body.Height, box.Body.Width }))
                        throw new InvalidDataException($"元件 {id} 的特征图形状无效");
                    var pixels = a.Doubles().Select(n => (float)n).ToArray();
                    if (pixels.Any(v => !float.IsFinite(v))) throw new InvalidDataException($"元件 {id} 的特征图含有非有限值");
                    return pixels;
                }
                return new Sample(box, ReadBody("gray_"), ReadBody("green_"), GetStat("median"), GetStat("scale"));
            }).ToArray();
            if (samples.Length == 0) throw new InvalidDataException("模板没有元件检测框");
            string sidecar = Path.ChangeExtension(packagePath, ".silver.npz");
            if (File.Exists(sidecar)) silver = new NativeComponentSilver(packagePath, sidecar, layout.W, layout.H);
        }
        catch { reference.Dispose(); throw; }
    }

    public void Dispose() => reference.Dispose();

    public GuangxunInspectionResult Inspect(HObject image, GuangxunToolInfo settings)
    {
        var input = new ComponentFrame(image);
        using var transform = Registration(view, reference, referencePixels, image, input, layout);
        using var aligned = GxRegistration.Warp(image, transform, layout.W, layout.H);
        var frame = new ComponentFrame(aligned);
        using var inverse = GxRegistration.Inverse(transform);
        var marks = new List<(Point[] Points, string Label)>();
        foreach (var sample in samples)
        {
            var b = sample.Box;
            var body = b.Body;
            string issue = null;
            var region = Corners(body.X, body.Y, body.X + body.Width, body.Y + body.Height);
            if (region.Any(p => !IsVisible(GxRegistration.Map(inverse, p), input.W, input.H)))
                issue = "检测区超出拍摄范围";
            else
            {
                var f = new ComponentFeatures(frame, b, sample.Gray, sample.Green, false);
                double Z(int n, double floor) => (f.Values[n] - sample.Median[n]) / Math.Max(floor, sample.Scale[n]);
                double green = Z(0, .02), difference = Z(1, .02), outside = Z(5, .02);
                // Displacement matters only after a green/difference gate, except for
                // the lower-right template's explicit scattered/damaged rule.
                if ((green >= 3 && difference >= 4) || (b.Rule == "lower_right_v8" && difference >= 8)
                    || (b.Rule == "lower_left_v8" && difference >= 5.5)
                    || (b.Rule == "four_pad_v8" && green >= 5.5))
                    f.MeasureShift(frame, b, sample.Green);
                issue = Decision(b.Rule, green, difference, Z(3, .015), outside);
            }
            if (issue != null) marks.Add((Corners(b.X, b.Y, b.Right, b.Bottom).Select(p => GxRegistration.Map(inverse, p)).ToArray(), b.Id + " " + issue));
        }
        if (silver != null)
            foreach (var mark in silver.Measure(aligned, frame, inverse, input.W, input.H, settings.SilverArea))
                marks.Add((mark.Points.Select(p => GxRegistration.Map(inverse, p)).ToArray(), mark.Label));
        var result = new GuangxunInspectionResult(marks.Count == 0, $"{view} 检测 {samples.Length} 个元件，发现 {marks.Count} 处异常");
        foreach (var mark in marks) result.AddMark(mark.Points, mark.Label);
        return result;
    }

    static string Decision(string rule, double green, double difference, double shift, double outside)
    {
        switch (rule)
        {
            case "lower_left_v8":
                if (green >= 5.5) return "缺失";
                if (difference >= 5.5 && shift >= 3) return "靠在一侧";
                break;
            case "lower_right_v8":
                if (green >= 7 && outside < 3) return "缺失";
                if (green >= 7 && outside >= 3 && difference >= 8) return "靠在一侧";
                if (difference >= 8 && shift >= 8) return green >= 3 ? "侧躺" : "破损乱摆";
                break;
            case "four_pad_v8":
                if (green >= 5.5 && (difference >= 4.5 || shift >= 15)) return "缺失";
                break;
        }
        // The field binary UI includes REVIEW in NG.
        return green >= 4.5 || (shift >= 6 && green >= 3 && difference >= 4) ? "元件异常" : null;
    }

    static HTuple Registration(string view, HObject reference, ComponentFrame refPixels, HObject current, ComponentFrame currentPixels, Layout layout)
    {
        if (refPixels.Same(currentPixels)) return new HTuple(layout.Matrix);
        bool front = view.StartsWith("DIANQIYUANJIAN", StringComparison.Ordinal);
        using var matched = front ? MatchFront(reference, current) : MatchBack(reference, refPixels, current);
        using var toBoard = new HTuple(layout.Matrix);
        return GxRegistration.Product(toBoard, matched);
    }

    internal static bool IsVisible(Point p, int w, int h) => double.IsFinite(p.X) && double.IsFinite(p.Y)
        && p.X >= -.001 && p.Y >= -.001 && p.X <= w - 1 + .001 && p.Y <= h - 1 + .001;

    internal static Point[] Corners(int x, int y, int right, int bottom) => new[]{
        new Point(x,y),new Point(right-1,y),new Point(right-1,bottom-1),new Point(x,bottom-1)};

    static Layout BoardLayout(Point[] marks, int w, int h)
    {
        if (marks.Length == 0)
        {
            using var identity = GxRegistration.Identity();
            return new(identity.DArr, w, h);
        }
        if (marks.Length != 4 || marks.Any(p => !IsVisible(p, w, h))) throw new InvalidDataException("摆正标记须为左上、右上、右下、左下四个参考点");
        if (marks[0].Y + marks[1].Y >= marks[2].Y + marks[3].Y || marks[0].X + marks[3].X >= marks[1].X + marks[2].X)
            throw new InvalidDataException("摆正标记须按左上、右上、右下、左下顺序");
        for (int i = 0; i < 4; i++)
            if (Vector.CrossProduct(marks[(i + 1) % 4] - marks[i], marks[(i + 2) % 4] - marks[(i + 1) % 4]) <= 0)
                throw new InvalidDataException("四个参考点必须按顺时针构成凸四边形");
        double bw = ((marks[1] - marks[0]).Length + (marks[2] - marks[3]).Length) / 2;
        double bh = ((marks[2] - marks[1]).Length + (marks[3] - marks[0]).Length) / 2;
        // HALCON's image transform uses row,column; the original annotation stores x,y.
        using var rows = new HTuple(marks.Select(p => p.Y).ToArray());
        using var cols = new HTuple(marks.Select(p => p.X).ToArray());
        using var dstR = new HTuple(new[] { 0d, 0, bh, bh }); using var dstC = new HTuple(new[] { 0d, bw, bw, 0 });
        using var empty = new HTuple();
        HOperatorSet.VectorToProjHomMat2d(rows, cols, dstR, dstC, "normalized_dlt", empty, empty, empty, empty, empty, empty, out var map, out var cov);
        using (map) using (cov)
        {
            var original = Corners(0, 0, w, h);
            var m = map.DArr;
            var denominators = original.Select(p => m[6] * p.Y + m[7] * p.X + m[8]).ToArray();
            if (denominators.Any(v => v * denominators[0] <= 0)) throw new InvalidDataException("四点向外投影不稳定");
            var corners = original.Select(p => GxRegistration.Map(map, p)).ToArray();
            double left = Math.Floor(corners.Min(p => p.X)), top = Math.Floor(corners.Min(p => p.Y));
            int width = checked((int)(Math.Ceiling(corners.Max(p => p.X)) - left + 1));
            int height = checked((int)(Math.Ceiling(corners.Max(p => p.Y)) - top + 1));
            if (width < 1 || height < 1 || (long)width * height > (long)w * h * 3 || Math.Max(width, height) > 3L * Math.Max(w, h))
                throw new InvalidDataException("摆正后的板图畸变过大");
            using var translate = GxRegistration.Translation(-top, -left);
            using var complete = GxRegistration.Product(translate, map);
            return new(complete.DArr, width, height);
        }
    }

    static Point[] Points(JsonElement list) => list.EnumerateArray().Select(p => new Point(p[0].GetDouble(), p[1].GetDouble())).ToArray();
    static void ValidateView(string profile)
    {
        if (!Views.Contains(profile)) throw new InvalidDataException($"未知的元件检测视图 {profile}");
    }
    static void CheckBox(ComponentBox b, Layout layout)
    {
        if (b.W < 4 || b.H < 4 || b.X < 0 || b.Y < 0 || b.Right > layout.W || b.Bottom > layout.H)
            throw new InvalidDataException($"元件 {b.Id} 的矩形过小或超出参考图");
    }
    static HObject DecodePng(byte[] encoded)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
        try { File.WriteAllBytes(path, encoded); HOperatorSet.ReadImage(out var image, path); return image; }
        finally { File.Delete(path); }
    }
}
