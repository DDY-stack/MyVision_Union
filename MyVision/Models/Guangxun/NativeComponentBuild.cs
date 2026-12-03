using HalconDotNet;
using MyVision.Models.Structures;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;

namespace MyVision.Models.Guangxun;

internal sealed partial class NativeComponentModel
{
    public static void Build(string profile, GuangxunBuildRequest request, GuangxunToolInfo settings)
    {
        ValidateView(profile);
        string referencePath = Path.GetFullPath(request.ReferencePath);
        var paths = GxRegistration.Images(request.OkDirectory)
            .Select(Path.GetFullPath).Append(referencePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length < 2) throw new InvalidDataException("除主参考图外至少还需要一张独立的 OK 图");
        foreach (string p in paths)
        {
            var match = Regex.Match(Path.GetFileNameWithoutExtension(p), @"(BM)?DIANQIYUANJIAN(\d+)$", RegexOptions.IgnoreCase);
            if (match.Success && (match.Groups[1].Success ? "AN" : "DIANQIYUANJIAN") + match.Groups[2].Value != profile)
                throw new InvalidDataException($"OK 图 {Path.GetFileName(p)} 与视图 {profile} 不匹配");
        }
        HOperatorSet.ReadImage(out var reference, referencePath);
        using (reference)
        {
            var pixels = new ComponentFrame(reference);
            using var doc = JsonDocument.Parse(File.ReadAllText(request.AnnotationPath));
            var annotation = doc.RootElement;
            Point[] marks = Array.Empty<Point>();
            if (annotation.TryGetProperty("an_board", out var board))
            {
                if (board.GetProperty("format").GetString() != BoardFormat || board.GetProperty("view").GetString() != profile
                   || !string.Equals(board.GetProperty("source_sha256").GetString(), pixels.SourceHash(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("板坐标标注与主参考图或当前视图不匹配");
                marks = Points(board.GetProperty("marks"));
            }
            var layout = BoardLayout(marks, pixels.W, pixels.H);
            if (annotation.TryGetProperty("imageWidth", out var iw) && iw.GetInt32() != layout.W
               || annotation.TryGetProperty("imageHeight", out var ih) && ih.GetInt32() != layout.H)
                throw new InvalidDataException("标注尺寸与主参考图不一致");
            var boxes = new List<ComponentBox>();
            var ids = new HashSet<string>();
            int number = 0;
            foreach (var shape in annotation.GetProperty("shapes").EnumerateArray())
            {
                number++;
                if (shape.GetProperty("label").GetString() != "component") continue;
                var points = Points(shape.GetProperty("points"));
                if (shape.GetProperty("shape_type").GetString() != "rectangle" || points.Length is not (2 or 4))
                    throw new InvalidDataException($"第 {number} 个元件标注必须是矩形");
                string id = shape.TryGetProperty("description", out var desc) ? desc.GetString()?.Trim() : "";
                if (Regex.IsMatch(id ?? "", @"^(AN[123]|DIANQIYUANJIAN[12])-P\d+$") && !id.StartsWith(profile + "-", StringComparison.Ordinal))
                    throw new InvalidDataException($"元件 {id} 与视图 {profile} 不符");
                if (!Regex.IsMatch(id ?? "", "^" + profile + @"-P\d+$")) id = $"{profile}-P{number:D4}";
                var box = new ComponentBox(id, (int)Math.Floor(points.Min(p => p.X)), (int)Math.Floor(points.Min(p => p.Y)),
                    (int)Math.Ceiling(points.Max(p => p.X)), (int)Math.Ceiling(points.Max(p => p.Y)), null);
                CheckBox(box, layout);
                if (!ids.Add(id)) throw new InvalidDataException("元件编号重复：" + id);
                boxes.Add(box);
            }
            if (boxes.Count == 0) throw new InvalidDataException("标注没有 component 矩形框");
            var frames = new List<ComponentFrame>();
            foreach (string p in paths)
            {
                HOperatorSet.ReadImage(out var current, p);
                using (current)
                {
                    var raw = new ComponentFrame(current);
                    using var transform = Registration(profile, reference, pixels, current, raw, layout);
                    using var inv = GxRegistration.Inverse(transform);
                    if (boxes.Any(b => Corners(b.Body.X, b.Body.Y, b.Body.X + b.Body.Width, b.Body.Y + b.Body.Height)
                           .Any(point => !IsVisible(GxRegistration.Map(inv, point), raw.W, raw.H))))
                        throw new InvalidDataException($"{Path.GetFileName(p)} 未覆盖全部元件");
                    using var aligned = GxRegistration.Warp(current, transform, layout.W, layout.H);
                    frames.Add(new ComponentFrame(aligned));
                }
            }
            string tempPng = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
            byte[] encoded;
            try { HOperatorSet.WriteImage(reference, "png", 0, tempPng); encoded = File.ReadAllBytes(tempPng); }
            finally { File.Delete(tempPng); }
            using var file = File.Create(request.OutputPath);
            using var archive = new ZipArchive(file, ZipArchiveMode.Create);
            NativeNumpy.Write(archive, "reference", "|u1", new[] { encoded.Length }, encoded);
            var stats = new Dictionary<string, object>();
            foreach (var box in boxes)
            {
                var body = box.Body;
                float[] MedianPatch(bool green)
                {
                    var bodies = frames.Select(f => f.Patch(body, green)).ToArray();
                    var work = new float[frames.Count]; var result = new float[bodies[0].Length];
                    for (int i = 0; i < result.Length; i++)
                    {
                        for (int j = 0; j < work.Length; j++) work[j] = bodies[j][i];
                        Array.Sort(work);
                        result[i] = (work[(work.Length - 1) / 2] + work[work.Length / 2]) * .5f;
                    }
                    var bytes = new byte[checked(result.Length * 4)];
                    Buffer.BlockCopy(result, 0, bytes, 0, bytes.Length);
                    NativeNumpy.Write(archive, (green ? "green_" : "gray_") + box.Id, "<f4", new[] { body.Height, body.Width }, bytes);
                    return result;
                }
                var gray = MedianPatch(false); var green = MedianPatch(true);
                var values = frames.Select(f =>
                {
                    var features = new ComponentFeatures(f, box, gray, green, true);
                    features.MeasureShift(f, box, green);
                    return features.Values;
                }).ToArray();
                var metrics = new Dictionary<string, object>();
                for (int k = 0; k < ComponentFeatures.Keys.Length; k++)
                {
                    var sorted = values.Select(row => row[k]).Order().ToArray();
                    double median = Percentile(sorted, .5);
                    var diffs = sorted.Select(v => Math.Abs(v - median)).Order().ToArray();
                    var scale = Math.Max(1e-5, Math.Max(1.4826 * Percentile(diffs, .5), Percentile(sorted, .75) - Percentile(sorted, .25)));
                    metrics.Add(ComponentFeatures.Keys[k], new { median, scale, min = sorted[0], max = sorted[^1] });
                }
                stats.Add(box.Id, metrics);
            }
            NativeNumpy.WriteText(archive, "manifest", JsonSerializer.Serialize(new
            {
                format = marks.Length == 0 ? OriginalFormat : BoardFormat,
                view = profile,
                marks = marks.Select(p => new[] { p.X, p.Y }),
                boxes = boxes.Select(b => new { roi_id = b.Id, box = new[] { b.X, b.Y, b.Right, b.Bottom } }),
                stats,
                normal_images = paths.Select(Path.GetFileName)
            }));
        }
    }

    static double Percentile(double[] sorted, double fraction)
    {
        double rank = (sorted.Length - 1) * fraction; int lo = (int)rank;
        return sorted[lo] + (rank - lo) * (sorted[(int)Math.Ceiling(rank)] - sorted[lo]);
    }
}
