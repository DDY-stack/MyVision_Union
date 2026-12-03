using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using HalconDotNet;
using MyVision.Models.Structures;

namespace MyVision.Models.Guangxun;

internal sealed class GxPartGeometry : IDisposable
{
    readonly string profile;
    readonly HObject reference;
    readonly GxBoard board;
    readonly JsonNode config;
    readonly List<NccPatch> patches = new();
    readonly List<Rect> targets = new();
    readonly List<Vector> offsets = new();
    readonly int top, bottom, left, right;

    static bool BoardProfile(string name) => name is "tia" or "guiguang_padim";
    static bool UsesGeometry(string name) => BoardProfile(name) || name is "pd" or "cocjiban";
    static JsonNode Section(JsonNode cfg, string profile) => BoardProfile(profile) ? cfg?["board"] ?? cfg :
        cfg?[profile]?["register"] ?? cfg?["register"] ?? cfg;
    internal static void Teach(string profile, GuangxunBuildRequest request)
    {
        if (!UsesGeometry(profile)) return;
        string basePath = string.IsNullOrWhiteSpace(request.ConfigPath) ? request.OutputPath : Path.GetDirectoryName(Path.GetFullPath(request.ConfigPath));
        var data = string.IsNullOrWhiteSpace(request.ConfigPath) ? new JsonObject() : Section(JsonNode.Parse(File.ReadAllText(request.ConfigPath)), profile)?.DeepClone() ?? new JsonObject();
        string Resolve(string path) => Path.GetFullPath(path, basePath);
        string reference = string.IsNullOrWhiteSpace(request.ReferencePath) ? (string)data["reference_image"] : request.ReferencePath;
        if (string.IsNullOrWhiteSpace(reference)) throw new InvalidDataException("该工件需要配准参考图。");
        HOperatorSet.ReadImage(out var image, Resolve(reference));
        using (image) HOperatorSet.WriteImage(image, "png", 0, Path.Combine(request.OutputPath, "geometry-reference.png"));
        data["reference_image"] = "geometry-reference.png";
        if (BoardProfile(profile))
        {
            string ann = string.IsNullOrWhiteSpace(request.AnnotationPath) ? (string)data["reference_json"] : request.AnnotationPath;
            if (!string.IsNullOrWhiteSpace(ann))
            {
                File.Copy(Resolve(ann), Path.Combine(request.OutputPath, "geometry-roi.json"));
                data["reference_json"] = "geometry-roi.json";
            }
            if (data["inset"] == null || !string.IsNullOrWhiteSpace(request.AnnotationPath) ||
                request.InsetTop + request.InsetBottom + request.InsetLeft + request.InsetRight != 0)
                data["inset"] = new JsonObject { ["top"] = request.InsetTop, ["bottom"] = request.InsetBottom, ["left"] = request.InsetLeft, ["right"] = request.InsetRight };
        }
        File.WriteAllText(Path.Combine(request.OutputPath, "geometry.json"), data.ToJsonString());
    }

    internal GxPartGeometry(string profile, string packagePath)
    {
        this.profile = profile;
        if (!UsesGeometry(profile)) return;
        string native = Path.Combine(packagePath, "geometry.json");
        config = File.Exists(native) ? JsonNode.Parse(File.ReadAllText(native)) :
            Section(JsonNode.Parse(File.ReadAllText(Path.Combine(packagePath, "config.json"))), profile);
        try
        {
            HOperatorSet.ReadImage(out reference, Path.GetFullPath((string)config["reference_image"], packagePath));
            if (BoardProfile(profile))
            {
                string annotation = (string)config["reference_json"];
                board = new GxBoard(reference, string.IsNullOrEmpty(annotation) ? null : Path.GetFullPath(annotation, packagePath), (string)config["roi_label"] ?? "detect");
                var inset = config["inset"]; int Side(string key) => inset is JsonObject ? (int?)inset[key] ?? 0 : (int?)inset ?? 33;
                top = Side("top"); bottom = Side("bottom"); left = Side("left"); right = Side("right");
                if (new[] { top, bottom, left, right }.Min() < 0 || board.Width <= left + right || board.Height <= top + bottom)
                    throw new InvalidDataException("隔离带超出检测区。");
            }
            else if (profile == "pd")
            {
                using var enhanced = Enhance(reference);
                patches.Add(new NccPatch(enhanced, Box(config["jianjie_bbox"])));
                foreach (var box in (JsonArray)config["boxes"]) targets.Add(Box(box));
                if (targets.Count != 4 || ((int?)config["roi_size"] ?? 180) <= 0) throw new InvalidDataException("PD 需要四个有效检测框。");
            }
            else
            {
                bool source = config["source_boxes"] != null;
                var boxes = (JsonArray)(config["source_boxes"] ?? config["boxes"]);
                if (boxes?.Count != 2) throw new InvalidDataException("极板需要上下两个检测框。");
                var frames = LocateChips(reference);
                try
                {
                    for (int i = 0; i < 2; i++)
                    {
                        var rect = Box(boxes[i]); var frame = frames[i]; var bounds = rect;
                        if (source)
                        {
                            var pts = new[] { rect.TopLeft, rect.TopRight, rect.BottomRight, rect.BottomLeft }.Select(p => GxRegistration.Map(frame.Transform, p)).ToArray();
                            bounds = new Rect(new Point(Math.Round(pts.Min(p => p.X)), Math.Round(pts.Min(p => p.Y))),
                                new Point(Math.Round(pts.Max(p => p.X)), Math.Round(pts.Max(p => p.Y))));
                        }
                        targets.Add(bounds); offsets.Add(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2) - frame.Center);
                        using var gray = GxRegistration.Gray(frame.Image);
                        patches.Add(new NccPatch(gray, bounds));
                    }
                }
                finally { foreach (var f in frames) f.Dispose(); }
            }
        }
        catch { Dispose(); throw; }
    }

    static Rect Box(JsonNode node)
    {
        if (node is not JsonArray arr || arr.Count != 4) throw new InvalidDataException("配准框需要四个坐标。");
        var values = arr.Select(n => (double)n).ToArray();
        if (values.Any(n => !double.IsFinite(n)) || values[2] <= values[0] || values[3] <= values[1]) throw new InvalidDataException("配准框坐标无效。");
        return new Rect(values[0], values[1], values[2] - values[0], values[3] - values[1]);
    }

    HObject Enhance(HObject image)
    {
        using var gray = GxRegistration.Gray(image); var (w, h) = GxRegistration.Size(gray);
        var grid = config["clahe"]?["tileGridSize"];
        int gx = (int?)grid?[0] ?? 16, gy = (int?)grid?[1] ?? 16;
        double clip = (double?)config["clahe"]?["clipLimit"] ?? 3;
        if (gx <= 0 || gy <= 0 || !double.IsFinite(clip) || clip <= 0) throw new InvalidDataException("PD 局部对比度参数无效。");
        HOperatorSet.EquHistoImageRect(gray, out var enhanced, "fast", Math.Max(3, w / gx) | 1, Math.Max(3, h / gy) | 1, Math.Min(1, clip / 256));
        return enhanced;
    }

    internal List<GxImagePart> Split(HObject image, GuangxunToolInfo settings)
    {
        var parts = new List<GxImagePart>();
        try
        {
            if (board != null)
            {
                using var match = GxRegistration.Match(reference, image, settings.MinInliers);
                using var full = GxRegistration.Product(board.ToBoard, match); using var offset = GxRegistration.Translation(-top, -left);
                using var crop = GxRegistration.Product(offset, full);
                parts.Add(new GxImagePart(GxRegistration.Warp(image, crop, board.Width - left - right, board.Height - top - bottom), GxRegistration.Inverse(crop)));
            }
            else if (profile == "pd")
            {
                if (!double.IsFinite(settings.PdMinScore) || settings.PdMinScore < 0 || settings.PdMinScore > 1) throw new InvalidDataException("PD 配准分数应在 0 至 1 之间。");
                using var enhanced = Enhance(image);
                var center = patches[0].Find(enhanced, settings.PdMinScore) ?? throw new InvalidDataException("PD 条带配准分数不足。");
                var shift = center - patches[0].Center; int size = (int?)config["roi_size"] ?? 180;
                using var identity = GxRegistration.Identity();
                foreach (var b in targets)
                    parts.Add(Crop(image, (int)Math.Round(b.X + b.Width / 2 + shift.X - size / 2.0), (int)Math.Round(b.Y + b.Height / 2 + shift.Y - size / 2.0),
                        size, size, identity, image));
            }
            else if (profile == "cocjiban")
            {
                int radius = (int?)config["search"] ?? 100; double threshold = (double?)config["score_th"] ?? .55;
                if (radius < 0 || !double.IsFinite(threshold) || threshold < 0 || threshold > 1) throw new InvalidDataException("极板精配准参数无效。");
                var frames = LocateChips(image);
                try
                {
                    for (int i = 0; i < 2; i++)
                    {
                        var frame = frames[i]; var center = frame.Center + offsets[i]; int w = (int)targets[i].Width, h = (int)targets[i].Height;
                        using var gray = GxRegistration.Gray(frame.Image);
                        HOperatorSet.GenRectangle1(out var window, center.Y - radius - 1, center.X - radius - 1, center.Y + radius + 1, center.X + radius + 1);
                        using var ownWin = window;
                        HOperatorSet.ReduceDomain(gray, window, out var search); using var ownSearch = search;
                        var found = patches[i].Find(search, threshold);
                        if (found is Point hit) center = hit + new Vector(w / 2.0 + targets[i].X - patches[i].Center.X, h / 2.0 + targets[i].Y - patches[i].Center.Y);
                        using var inverse = GxRegistration.Inverse(frame.Transform);
                        parts.Add(Crop(frame.Image, (int)Math.Round(center.X - w / 2.0), (int)Math.Round(center.Y - h / 2.0), w, h, inverse, image));
                    }
                }
                finally { foreach (var f in frames) f.Dispose(); }
            }
            else parts.Add(new GxImagePart(image.CopyObj(1, 1), GxRegistration.Identity()));
            return parts;
        }
        catch { foreach (var part in parts) part.Dispose(); throw; }
    }

    static GxImagePart Crop(HObject current, int x, int y, int w, int h, HTuple toSource, HObject source)
    {
        var size = GxRegistration.Size(current); var input = GxRegistration.Size(source);
        if (x < 0 || y < 0 || w < 1 || h < 1 || x + w > size.Width || y + h > size.Height) throw new InvalidDataException("检测框不完整或超出图像。");
        using var translate = GxRegistration.Translation(y, x);
        using var inverse = GxRegistration.Product(toSource, translate);
        foreach (var corner in GxRegistration.Corners(w, h).Select(p => GxRegistration.Map(inverse, p)))
            if (corner.X < -.01 || corner.Y < -.01 || corner.X > input.Width - .99 || corner.Y > input.Height - .99)
                throw new InvalidDataException("检测框超出采集视野。");
        HOperatorSet.CropPart(current, out var crop, y, x, w, h);
        return new GxImagePart(crop, new HTuple(inverse.DArr));
    }

    sealed record ChipFrame(HObject Image, HTuple Transform, Point Center) : IDisposable
    { public void Dispose() { Image.Dispose(); Transform.Dispose(); } }

    List<ChipFrame> LocateChips(HObject image)
    {
        var size = GxRegistration.Size(image);
        HOperatorSet.AccessChannel(image, out var red, 1); using var ownRed = red;
        HOperatorSet.BinaryThreshold(red, out var lit, "max_separability", "light", out var threshold); using var ownLit = lit; using var t = threshold;
        HOperatorSet.ClosingRectangle1(lit, out var closed, 15, 15); using var ownClosed = closed;
        HOperatorSet.Connection(closed, out var blobs); using var ownBlobs = blobs;
        HOperatorSet.AreaCenter(blobs, out var area, out var row, out var col); using var a = area; using var r = row; using var c = col;
        var indices = Enumerable.Range(0, area.Length).Where(i => area[i].D > 0).OrderByDescending(i => area[i].D).Take(2).OrderBy(i => row[i].D).ToArray();
        if (indices.Length != 2) throw new InvalidDataException("未找到上下两块金板。");
        var margin = config["margin"]; int[] defaults = { 120, 30, 120, 120 };
        int M(int i) => margin is JsonArray ? (int)margin[i] : (int?)margin ?? defaults[i];
        var frames = new List<ChipFrame>();
        try
        {
            foreach (int i in indices)
            {
                HOperatorSet.SelectObj(blobs, out var blob, i + 1); using var ownBlob = blob;
                HOperatorSet.SmallestRectangle2(blob, out var ry, out var cx, out var phi, out var l1, out var l2);
                using var oy = ry; using var ox = cx; using var op = phi; using var ol1 = l1; using var ol2 = l2;
                HOperatorSet.SmallestRectangle1(blob, out var y0, out var x0, out var y1, out var x1);
                using var ay = y0; using var ax = x0; using var by = y1; using var bx = x1;
                double cs = Math.Cos(phi.D), sn = Math.Sin(phi.D);
                using var rot = new HTuple(new[] { cs, sn, 0, -sn, cs, 0, 0, 0, 1 });
                var corners = GxRegistration.Corners(size.Width + 1, size.Height + 1).Select(p => GxRegistration.Map(rot, p)).ToArray();
                double xmin = corners.Min(p => p.X), ymin = corners.Min(p => p.Y);
                using var origin = GxRegistration.Translation(-ymin, -xmin); using var full = GxRegistration.Product(origin, rot);
                var centroid = GxRegistration.Map(full, new Point(col[i].D, row[i].D));
                double w = x1.D - x0.D + 1, h = y1.D - y0.D + 1;
                int x = Math.Max(0, (int)(centroid.X - w / 2 - M(2))), y = Math.Max(0, (int)(centroid.Y - h / 2 - M(0)));
                int right = Math.Min((int)(corners.Max(p => p.X) - xmin), (int)(centroid.X + w / 2 + M(3)));
                int bottom = Math.Min((int)(corners.Max(p => p.Y) - ymin), (int)(centroid.Y + h / 2 + M(1)));
                if (right <= x || bottom <= y) throw new InvalidDataException("金板摆正区域无效。");
                using var local = GxRegistration.Translation(-y, -x);
                using var transform = GxRegistration.Product(local, full);
                frames.Add(new ChipFrame(GxRegistration.Warp(image, transform, right - x, bottom - y), new HTuple(transform.DArr), centroid - new Vector(x, y)));
            }
            return frames;
        }
        catch { foreach (var frame in frames) frame.Dispose(); throw; }
    }

    sealed class NccPatch : IDisposable
    {
        readonly HTuple model;
        internal Point Center { get; }
        internal NccPatch(HObject gray, Rect box)
        {
            var size = GxRegistration.Size(gray);
            if (box.Left < 0 || box.Top < 0 || box.Right > size.Width || box.Bottom > size.Height) throw new InvalidDataException("参考图配准框越界。");
            HOperatorSet.GenRectangle1(out var region, box.Top, box.Left, box.Bottom - 1, box.Right - 1);
            using var ownRegion = region;
            HOperatorSet.ReduceDomain(gray, region, out var patch); using var ownPatch = patch;
            HOperatorSet.CreateNccModel(patch, "auto", 0, 0, "auto", "use_polarity", out model);
            Center = new Point(Math.Floor(box.Left + (box.Width - 1) / 2 + .5), Math.Floor(box.Top + (box.Height - 1) / 2 + .5));
        }
        internal Point? Find(HObject image, double min)
        {
            HOperatorSet.FindNccModel(image, model, 0, 0, min, 1, .5, "true", 0, out var row, out var col, out var angle, out var score);
            using (row) using (col) using (angle) using (score) return score.Length == 0 ? null : new Point(col.D, row.D);
        }
        public void Dispose() { HOperatorSet.ClearNccModel(model); model.Dispose(); }
    }

    public void Dispose() { foreach (var patch in patches) patch.Dispose(); reference?.Dispose(); board?.Dispose(); }
}
