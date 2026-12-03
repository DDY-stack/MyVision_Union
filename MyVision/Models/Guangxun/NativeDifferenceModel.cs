using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using HalconDotNet;
using MyVision.Models.Structures;

namespace MyVision.Models.Guangxun;

internal sealed class NativeDifferenceModel : IGuangxunModel
{
    readonly HObject anchor, template, valid, sourceReference;
    readonly HTuple referenceToBoard;
    readonly int top, bottom, left, right, width, height;
    readonly JsonNode parameters;
    internal NativeDifferenceModel(string package)
    {
        string PathOf(string name) => Path.Combine(package, name);
        try
        {
            template = ReadGray(PathOf("template.png")); anchor = ReadGray(PathOf("align_ref.png"));
            (width, height) = GxRegistration.Size(template);
            if (File.Exists(PathOf("source_to_board.json")))
            {
                var values = System.Text.Json.JsonSerializer.Deserialize<double[]>(File.ReadAllText(PathOf("source_to_board.json")));
                if (values?.Length != 9 || values.Any(v => !double.IsFinite(v))) throw new InvalidDataException("参考图单应矩阵无效。");
                referenceToBoard = new HTuple(values);
                sourceReference = ReadGray(PathOf("source_ref.png"));
            }
            parameters = JsonNode.Parse(File.ReadAllText(PathOf("params.json"))) ?? throw new InvalidDataException("差分参数为空。");
            var meta = File.Exists(PathOf("build_meta.json")) ? JsonNode.Parse(File.ReadAllText(PathOf("build_meta.json"))) : null;
            var inset = meta?["inset"];
            top = (int?)inset?["top"] ?? 0; bottom = (int?)inset?["bottom"] ?? 0;
            left = (int?)inset?["left"] ?? 0; right = (int?)inset?["right"] ?? 0;
            var (w, h) = GxRegistration.Size(anchor);
            if (new[] { top, bottom, left, right }.Min() < 0 || w <= left + right || h <= top + bottom) throw new InvalidDataException("隔离带超出配准图。");
            using var board = LoadMask(PathOf("board_mask.png"), true);
            if ((int?)meta?["n_shield"] > 0 && !File.Exists(PathOf("shield_mask.png"))) throw new InvalidDataException("模板缺少已标注的屏蔽掩膜。");
            using var shield = LoadMask(PathOf("shield_mask.png"), false);
            HOperatorSet.Difference(board, shield, out valid);
            HOperatorSet.AreaCenter(valid, out var area, out var cy, out var cx);
            using (area) using (cx) using (cy) if (area.D <= 0) throw new InvalidDataException("有效检测区域为空。");
        }
        catch { Dispose(); throw; }
    }

    static HObject ReadGray(string path)
    {
        HOperatorSet.ReadImage(out var image, path);
        using (image) return GxRegistration.Gray(image);
    }

    HObject LoadMask(string path, bool full)
    {
        HObject mask;
        if (File.Exists(path))
        {
            using var image = ReadGray(path);
            if (GxRegistration.Size(image) != (width, height)) throw new InvalidDataException("模板掩膜尺寸错误。");
            HOperatorSet.Threshold(image, out mask, 1, 255);
        }
        else if (full) HOperatorSet.GenRectangle1(out mask, 0, 0, height - 1, width - 1);
        else HOperatorSet.GenEmptyRegion(out mask);
        return mask;
    }

    internal static void Build(GuangxunBuildRequest request, GuangxunToolInfo settings)
    {
        HOperatorSet.ReadImage(out var reference, request.ReferencePath);
        using var ownRef = reference;
        using var board = new GxBoard(reference, request.AnnotationPath);
        int top = request.InsetTop, bottom = request.InsetBottom, left = request.InsetLeft, right = request.InsetRight;
        int w = board.Width - left - right, h = board.Height - top - bottom;
        if (new[] { top, bottom, left, right }.Min() < 0 || w <= 0 || h <= 0) throw new InvalidDataException("隔离带超出检测区。");
        string Dest(string file) => Path.Combine(request.OutputPath, file);
        HOperatorSet.WriteImage(reference, "png", 0, Dest("source_ref.png"));
        File.WriteAllText(Dest("source_to_board.json"), System.Text.Json.JsonSerializer.Serialize(board.ToBoard.DArr));
        using var anchor = GxRegistration.Warp(reference, board.ToBoard, board.Width, board.Height);
        HOperatorSet.WriteImage(anchor, "png", 0, Dest("align_ref.png"));
        using var boardMask = board.Mask(new[] { board.Polygon }, top, left, w, h);
        using var shieldMask = board.Mask(board.Shields, top, left, w, h);
        HOperatorSet.WriteImage(boardMask, "png", 0, Dest("board_mask.png")); HOperatorSet.WriteImage(shieldMask, "png", 0, Dest("shield_mask.png"));
        var paths = GxRegistration.Images(request.OkDirectory).ToList();
        if (paths.Count == 0 && !string.IsNullOrWhiteSpace(request.OkDirectory)) throw new InvalidDataException("OK 样本目录没有图像。");
        if (paths.Count == 0) paths.Add(request.ReferencePath);
        HOperatorSet.GenEmptyObj(out var stack);
        try
        {
            foreach (string path in paths)
            {
                HOperatorSet.ReadImage(out var image, path);
                using var ownImage = image;
                using var match = StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(path), Path.GetFullPath(request.ReferencePath))
                    ? GxRegistration.Identity() : GxRegistration.Match(reference, image, settings.MinInliers);
                using var full = GxRegistration.Product(board.ToBoard, match); using var offset = GxRegistration.Translation(-top, -left);
                using var crop = GxRegistration.Product(offset, full); using var aligned = GxRegistration.Warp(image, crop, w, h);
                HOperatorSet.ConcatObj(stack, aligned, out var next); stack.Dispose(); stack = next;
            }
            HOperatorSet.CountChannels(reference, out var channels);
            using var ownChannels = channels;
            HOperatorSet.GenEmptyObj(out var medians);
            try
            {
                for (int i = 1; i <= channels.I; i++)
                {
                    using var samples = SampleChannels(stack, paths.Count, i);
                    HOperatorSet.RankN(samples, out var low, (paths.Count + 1) / 2);
                    using var ownLow = low;
                    HObject median;
                    if (paths.Count % 2 != 0) median = low.CopyObj(1, 1);
                    else
                    {
                        HOperatorSet.RankN(samples, out var high, paths.Count / 2 + 1); using var ownHigh = high;
                        HOperatorSet.AddImage(low, high, out median, .5, 0);
                    }
                    using (median)
                    { HOperatorSet.ConcatObj(medians, median, out var next); medians.Dispose(); medians = next; }
                }
                HOperatorSet.ChannelsToImage(medians, out var combined);
                using (combined) HOperatorSet.WriteImage(combined, "png", 0, Dest("template.png"));
            }
            finally { medians.Dispose(); }
        }
        finally { stack.Dispose(); }
        File.WriteAllText(Dest("params.json"), System.Text.Json.JsonSerializer.Serialize(new { method = "diff", pct = settings.Pct ?? 99.7, min_area = settings.MinArea ?? 60, open_k = settings.OpenK ?? 3, max_aspect = settings.MaxAspect ?? 0 }));
        File.WriteAllText(Dest("build_meta.json"), System.Text.Json.JsonSerializer.Serialize(new { inset = new { top, bottom, left, right }, n_shield = board.Shields.Count, ok_images = paths.Select(Path.GetFileName) }));
    }

    static HObject SampleChannels(HObject stack, int count, int channel)
    {
        HOperatorSet.GenEmptyObj(out var planes);
        try
        {
            for (int j = 1; j <= count; j++)
            {
                HOperatorSet.SelectObj(stack, out var image, j); using var own = image;
                HOperatorSet.AccessChannel(image, out var plane, channel); using var ownPlane = plane;
                HOperatorSet.ConcatObj(planes, plane, out var next); planes.Dispose(); planes = next;
            }
            HOperatorSet.ChannelsToImage(planes, out var samples); return samples;
        }
        finally { planes.Dispose(); }
    }

    public GuangxunInspectionResult Inspect(HObject image, GuangxunToolInfo settings)
    {
        double pct = settings.Pct ?? (double?)parameters["pct"] ?? 99.7, areaMin = settings.MinArea ?? (double?)parameters["min_area"] ?? 60,
            aspect = settings.MaxAspect ?? (double?)parameters["max_aspect"] ?? 0;
        int open = settings.OpenK ?? (int?)parameters["open_k"] ?? 3;
        if (!double.IsFinite(pct) || pct < 0 || pct > 100 || !double.IsFinite(areaMin) || areaMin < 0 ||
            !double.IsFinite(aspect) || aspect < 0 || open < 0 || open > Math.Min(width, height)) throw new InvalidDataException("差分阈值或形态学参数超出范围。");
        using var match = GxRegistration.Match(sourceReference ?? anchor, image, settings.MinInliers);
        using var toBoard = referenceToBoard == null ? new HTuple(match.DArr) : GxRegistration.Product(referenceToBoard, match);
        var (w, h) = GxRegistration.Size(anchor);
        double sy = (double)height / (h - top - bottom), sx = (double)width / (w - left - right);
        using var adjust = new HTuple(new[] { sy, 0, (.5 - top) * sy - .5, 0, sx, (.5 - left) * sx - .5, 0, 0, 1 });
        using var crop = GxRegistration.Product(adjust, toBoard); using var back = GxRegistration.Inverse(crop);
        using var gray = GxRegistration.Gray(image); using var aligned = GxRegistration.Warp(gray, crop, width, height);
        HOperatorSet.AbsDiffImage(template, aligned, out var diff, 1); using var ownDiff = diff;
        HOperatorSet.GrayHisto(valid, diff, out var absolute, out var relative);
        using var ownAbs = absolute; using var ownRel = relative;
        var counts = absolute.LArr;
        double rank = (counts.Sum() - 1) * (pct / 100);
        int ValueAt(long index)
        {
            long sum = 0;
            for (int i = 0; i < counts.Length; i++) if ((sum += counts[i]) > index) return i;
            throw new InvalidDataException("有效检测区域为空。");
        }
        int low = ValueAt((long)rank); double threshold = low + (rank - Math.Floor(rank)) * (ValueAt((long)Math.Ceiling(rank)) - low);
        int peak = Array.FindLastIndex(counts, n => n > 0);
        if (peak <= threshold) return new(true, "差分检测发现 0 处异常", peak, threshold);
        HOperatorSet.Threshold(diff, out var raw, (int)threshold + 1, 255); using var ownRaw = raw;
        HOperatorSet.Intersection(raw, valid, out var masked); using var ownMasked = masked;
        HObject filtered;
        if (open > 1) HOperatorSet.OpeningRectangle1(masked, out filtered, open, open); else filtered = masked.CopyObj(1, 1);
        using var ownFiltered = filtered;
        HOperatorSet.Connection(filtered, out var connected); using var ownConnected = connected;
        HOperatorSet.AreaCenter(connected, out var areas, out var ys, out var xs);
        using var ownAreas = areas; using var ownYs = ys; using var ownXs = xs;
        HOperatorSet.SmallestRectangle1(connected, out var r1, out var c1, out var r2, out var c2);
        using var rr = r1; using var cc = c1; using var rr2 = r2; using var cc2 = c2;
        var marks = new List<(Point[], string)>();
        for (int i = 0; i < areas.Length; i++)
        {
            double a = areas[i].D, x = c1[i].D, y = r1[i].D, x2 = c2[i].D, y2 = r2[i].D, dx = x2 - x + 1, dy = y2 - y + 1;
            if (a <= 0 || a < areaMin || aspect > 0 && Math.Max(dx, dy) / Math.Min(dx, dy) > aspect) continue;
            var pts = new[] { new Point(x, y), new Point(x2, y), new Point(x2, y2), new Point(x, y2) };
            marks.Add((pts.Select(p => GxRegistration.Map(back, p)).ToArray(), $"差分异常 {a:0} px"));
        }
        var result = new GuangxunInspectionResult(marks.Count == 0, $"差分检测发现 {marks.Count} 处异常", peak, threshold);
        foreach (var mark in marks) result.AddMark(mark.Item1, mark.Item2);
        return result;
    }
    public void Dispose() { anchor?.Dispose(); template?.Dispose(); valid?.Dispose(); sourceReference?.Dispose(); referenceToBoard?.Dispose(); }
}
