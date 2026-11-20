using HalconDotNet;
using MyVision.Models.Structures;
using OnnxLibary;
using OpenCvSharp;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime.Tensors;
using OnnxLibary.Yolo;

int passed = 0;
int failed = 0;
foreach (double direction in new[] { 0.0, -10, 35, 90, 180, -175 })
{
    var tip = new Point2d(250, 180);
    var first = Direction(direction + 22.5);
    var second = Direction(direction - 22.5);
    var a = new Point2d(tip.X - first.X * 140, tip.Y - first.Y * 140);
    var b = new Point2d(tip.X - first.X * 60, tip.Y - first.Y * 60);
    var c = new Point2d(tip.X - second.X * 130, tip.Y - second.Y * 130);
    var d = new Point2d(tip.X - second.X * 50, tip.Y - second.Y * 50);
    foreach (bool reverseFirst in new[] { false, true })
    foreach (bool reverseSecond in new[] { false, true })
    {
        var manual = NeedleAngleMeasurement.Measure(reverseFirst ? b : a, reverseFirst ? a : b,
            reverseSecond ? d : c, reverseSecond ? c : d);
        Require(manual.Success, "manual angle measurement accepts two separated straight side segments");
        Require(Math.Abs(manual.OpeningDegrees - 45) < .000001 &&
            Math.Abs((manual.DirectionDegrees - direction + 540) % 360 - 180) < .000001,
            "manual opening and directed bisector are independent of endpoint order");
        Require(Math.Abs(manual.Intersection.X - tip.X) < .000001 && Math.Abs(manual.Intersection.Y - tip.Y) < .000001,
            "manual measurement extrapolates correct intersection without clicking missing tip");
    }
    Point2d Transform(Point2d p) => new(p.X * 2.5 + 1000, p.Y * 2.5 + 2000);
    var transformed = NeedleAngleMeasurement.Measure(Transform(a), Transform(b), Transform(c), Transform(d));
    Require(transformed.Success && Math.Abs(transformed.OpeningDegrees - 45) < .000001 &&
        Math.Abs((transformed.DirectionDegrees - direction + 540) % 360 - 180) < .000001,
        "source image scale and translation do not change manual angles");
}
var screenshotAngle = NeedleAngleMeasurement.Measure(new Point2d(425, 108), new Point2d(585, 186),
    new Point2d(450, 283), new Point2d(585, 186));
Require(screenshotAngle.Success && screenshotAngle.OpeningDegrees > 60 && screenshotAngle.OpeningDegrees < 64,
    "manual tool reports screenshot's wrong angle independently of automatic geometry constraints");
Require(!NeedleAngleMeasurement.Measure(new(0, 0), new(0, 0), new(10, 10), new(30, 20)).Success,
    "manual tool rejects coincident points");
Require(!NeedleAngleMeasurement.Measure(new(0, 0), new(3, 0), new(10, 10), new(30, 20)).Success,
    "manual tool rejects insufficient point spacing");
Require(!NeedleAngleMeasurement.Measure(new(0, 0), new(30, 0), new(0, 10), new(30, 10)).Success,
    "manual tool rejects parallel lines");
Require(!NeedleAngleMeasurement.Measure(new(0, 0), new(30, 30), new(0, 30), new(30, 0)).Success,
    "manual tool reports ambiguous crossing segments instead of choosing a reversed needle axis");
Require(!NeedleAngleMeasurement.Measure(new(double.NaN, 0), new(30, 30), new(0, 30), new(30, 0)).Success,
    "manual tool rejects nonfinite coordinates");
foreach (double angle in new[] { 0.0, 35, 90, 180, 270 })
foreach (int missing in new[] { 0, 12, 30 })
{
    using var image = Needle(missing, angle);
    var result = BeautyNeedleInspector.Measure(image, new Rect2d(60, 60, 240, 240), Geometry(-angle));
    Require(result.Success, $"{angle}deg missing {missing}: {result.FailureReason}");
    Require(Math.Abs(result.MissingLengthPixels - missing) < 3,
        $"{angle}deg expected {missing}px got {result.MissingLengthPixels:F3}px, tip {result.ExpectedTip}");
    if (result.Success)
    {
        var first = new Point2d(result.ExpectedTip.X - result.UpperStart.X, result.ExpectedTip.Y - result.UpperStart.Y);
        var second = new Point2d(result.ExpectedTip.X - result.LowerStart.X, result.ExpectedTip.Y - result.LowerStart.Y);
        Require(Geometry(-angle).Accepts(first, second), "displayed fit must satisfy fixed direction and opening constraints");
        if (missing > 0)
        {
            var axis = Geometry(-angle).Axis;
            double dx = result.ExpectedTip.X - result.ActualTip.X, dy = result.ExpectedTip.Y - result.ActualTip.Y;
            Require(Math.Abs(dx * axis.Y - dy * axis.X) < .001, "missing length is measured along the fixed axis");
        }
    }
}
var fixedGeometry = new NeedleGeometryConstraints();
Require(fixedGeometry.Accepts(Direction(13), Direction(-33)), "normal fixed needle directions accepted");
Require(!fixedGeometry.Accepts(new Point2d(160, 78), new Point2d(135, -97)),
    "reported screenshot's wrong 62 degree circular-base combination rejected");
Require(!fixedGeometry.Accepts(Direction(45), Direction(0)), "wrong bisector rejected even with correct opening");
Require(!fixedGeometry.Accepts(Direction(29), Direction(-24)), "one wrong side cannot compensate using the other side");
Require(fixedGeometry.Accepts(Direction(15.5), Direction(-19.5)),
    "individual edge range must include valid combinations of center tolerance and half opening tolerance");
Require(!fixedGeometry.Accepts(Direction(193), Direction(147)), "opposite needle direction rejected");
using (var correct = Needle(12, 0))
{
    Require(!BeautyNeedleInspector.Measure(correct, new Rect2d(60, 60, 240, 240), Geometry(25)).Success,
        "fixed axis rejects incorrectly oriented image candidates");
    Require(!BeautyNeedleInspector.Measure(correct, new Rect2d(60, 60, 240, 240),
        new NeedleGeometryConstraints { DirectionDegrees = double.NaN }).Success, "invalid geometry does not calculate a length");
    Cv2.Circle(correct, new Point(245, 180), 3, Scalar.All(235), -1);
    var reflection = BeautyNeedleInspector.Measure(correct, new Rect2d(60, 60, 240, 240), Geometry());
    Require(reflection.Success && Math.Abs(reflection.MissingLengthPixels - 12) < 3,
        "internal reflection must not become the fracture endpoint");
}
using (var roundBase = new Mat(360, 360, MatType.CV_8UC1, Scalar.All(180)))
{
    Cv2.Circle(roundBase, new Point(120, 180), 85, Scalar.All(85), -1);
    Cv2.FillConvexPoly(roundBase, new[] { new Point(80, 100), new Point(268, 175),
        new Point(268, 185), new Point(80, 260) }, Scalar.All(35));
    var result = BeautyNeedleInspector.Measure(roundBase, new Rect2d(60, 60, 240, 240), Geometry());
    Require(result.Success && Math.Abs(result.MissingLengthPixels - 12) < 3,
        "fixed-direction calipers measure needle sides instead of circular base");
}
using (var wide = new Mat(360, 360, MatType.CV_8UC1, Scalar.All(180)))
{
    Cv2.FillConvexPoly(wide, new[] { new Point(80, 60), new Point(268, 173), new Point(268, 187), new Point(80, 300) }, Scalar.All(35));
    Require(!BeautyNeedleInspector.Measure(wide, new Rect2d(60, 40, 240, 280), Geometry()).Success,
        "oversized opening is rejected by image measurement, not just direction helper");
}
using (var blank = new Mat(360, 360, MatType.CV_8UC1, Scalar.All(180)))
{
    Require(!BeautyNeedleInspector.Measure(blank, new Rect2d(60, 60, 240, 240)).Success, "blank fails measurement");
    Require(!BeautyNeedleInspector.Measure(blank, new Rect2d(0, 60, 240, 240)).Success, "clipped image fails measurement");
    Cv2.Circle(blank, new Point(180, 180), 70, Scalar.All(35), -1);
    Require(!BeautyNeedleInspector.Measure(blank, new Rect2d(60, 60, 240, 240)).Success, "round tail alone is not a needle");
}
var old = JsonSerializer.Deserialize<DeepLearningInfo>("{}");
Require(!old.IsBeautyNeedlePatch, "old configuration keeps feature disabled");
Require(old.BeautyNeedleDirectionAngle == -10 && old.BeautyNeedleAxisTolerance == 8 && old.BeautyNeedleTipAngle == 45
    && old.BeautyNeedleTipAngleTolerance == 10, "old configuration gains fixed direction constraints");
var settings = new DeepLearningInfo { IsBeautyNeedlePatch = true, BeautyNeedleLabelIndex = 0, BeautyNeedleLengthThreshold = .1,
    BeautyNeedleDirectionAngle = 0 };
settings.LabelInfoList.Add(new MyVision.Models.Structures.LabelInfo("ng") { IsLengthThreshold = true, LengthThreshold = 999 });
settings.LabelInfoList.Add(new MyVision.Models.Structures.LabelInfo("other"));
var restored = JsonSerializer.Deserialize<DeepLearningInfo>(JsonSerializer.Serialize(settings));
Require(restored.IsBeautyNeedlePatch && restored.BeautyNeedleLengthThreshold == .1 && restored.BeautyNeedleLabelIndex == 0,
    "measurement parameters survive serialization");
Require(restored.BeautyNeedleDirectionAngle == 0 && restored.BeautyNeedleAxisTolerance == 8
    && restored.BeautyNeedleTipAngle == 45 && restored.BeautyNeedleTipAngleTolerance == 10,
    "all fixed geometry parameters survive serialization");
// 指定类别的新测量阈值替代旧的检测框长度阈值，其他类别不受影响。
var items = new List<OnnxResult> { Item(0, 9), Item(0, 10), Item(0, 11), Item(0, null), Item(1, null) };
settings.Filtering(ref items, .01);
Require(items.Count == 4, "below threshold removed, equal/above/failure and other class retained");
Require(Math.Abs(items[0].basic.DisplayLength - .1) < .000001, "pixel to mm conversion");
Require(settings.BuildResultLabelMessage(items[0]).Contains("断针0.1000mm"), "measurement label uses missing length");
Require(settings.BuildResultLabelMessage(items[2]).Contains("测量失败"), "failed label never reports zero missing length");
Require(settings.BuildResultLabelMessage(items[2], true).Contains("break=FAILED"), "saved-image failure label remains readable");
Require(settings.BuildResultLabelMessage(items[3]) == "other_0.90", "other class label unchanged");
settings.BeautyNeedleLengthThreshold = .7;
items = new() { Item(0, 7) };
settings.Filtering(ref items, .1);
Require(items.Count == 1, "threshold comparison does not lose precision in float display field");
settings.BeautyNeedleLengthThreshold = .1;
items = new() { new OnnxResult { basic = new ResultDataBasic { Label = 0 } } };
settings.Filtering(ref items, .01);
Require(settings.BuildResultLabelMessage(items[0]).Contains("测量失败"), "missing measurement remains visible as failed NG");
settings.IsBeautyNeedlePatch = false;
items = new() { Item(0, null) };
settings.Filtering(ref items, .01);
Require(items.Count == 0, "disabled feature restores old filtering");

// 从真实裁图调用后处理，验证工作区偏移和毫米单位；无需加载模型。
using (var synthetic = Needle(12, 0))
{
    HOperatorSet.GenImage1(out HObject hImage, "byte", synthetic.Width, synthetic.Height, synthetic.Data);
    using (hImage)
    {
        settings.IsBeautyNeedlePatch = true;
        items = new() { new OnnxResult { basic = new ResultDataBasic
            { X1 = 1060, Y1 = 2060, X2 = 1300, Y2 = 2300, Label = 0, Confidence = .9f } } };
        settings.PostprocessYolo(hImage, ref items, .01, 1000, 2000);
        Require(items.Count == 1 && items[0].NeedleMeasurement.Success, "cropped image postprocessing retains long break");
        Require(Math.Abs(items[0].NeedleMeasurement.ExpectedTip.X - 1280) < 3 &&
            Math.Abs(items[0].NeedleMeasurement.ExpectedTip.Y - 2180) < 3, "measurement restores full image coordinates");
        Require(Math.Abs(items[0].basic.DisplayLength - .12) < .03, "integration uses source pixels and calibration");
        settings.BeautyNeedleLengthThreshold = 1;
        settings.PostprocessYolo(hImage, ref items, .01, 1000, 2000);
        Require(items.Count == 0, "integration releases below-threshold detection");
        settings.BeautyNeedleLabelIndex = 9;
        bool rejected = false;
        try { settings.PostprocessYolo(hImage, ref items, .01, 1000, 2000); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "invalid label cannot silently release all candidates");

        settings.BeautyNeedleLabelIndex = 0;
        settings.BeautyNeedleLengthThreshold = .1;
        bool invalidScaleRejected = false;
        try { settings.PostprocessYolo(hImage, ref items, double.NaN, 1000, 2000); }
        catch (InvalidOperationException) { invalidScaleRejected = true; }
        Require(invalidScaleRejected, "invalid calibration rejected");

        var region = new RegionInfo { X1 = 1000, Y1 = 2000, X2 = 1359, Y2 = 2359, DeepLearningInfo = settings };
        settings.yolo = new FixedYolo(30, 30, 150, 150);
        var normal = region.RunDeepLearning(hImage, .01);
        Require(normal.Count == 1 && normal[0].NeedleMeasurement.Success, "ordinary inference runs needle postprocessing");
        Require(Math.Abs(normal[0].basic.DisplayLength - .12) < .03, "half-size model restores source measurement scale");
        settings.InferRois.Add(new YoloInferRoi
        {
            HasRegion = true, RoiType = HDrawingObject.HDrawingObjectType.RECTANGLE1,
            RoiData = new List<double> { 40, 40, 359, 359 }
        });
        settings.yolo = new FixedYolo(11.25f, 11.25f, 146.25f, 146.25f);
        var sub = region.RunDeepLearning(hImage, .01);
        Require(sub.Count == 1 && sub[0].NeedleMeasurement.Success, "sub-ROI inference runs needle postprocessing");
        Require(Math.Abs(sub[0].basic.DisplayLength - normal[0].basic.DisplayLength) < .001,
            "ordinary and sub-ROI inference agree after offset and resize restoration");
        Require(Math.Abs(sub[0].NeedleMeasurement.ExpectedTip.X - 1280) < 3,
            "sub-ROI measurement includes both global and sub-ROI offsets");
        HOperatorSet.Compose3(hImage, hImage, hImage, out HObject rgb);
        using (rgb)
        {
            var color = region.RunDeepLearning(rgb, .01);
            Require(color.Count == 1 && Math.Abs(color[0].basic.DisplayLength - sub[0].basic.DisplayLength) < .001,
                "RGB images produce the same measurement as grayscale");
        }
        HOperatorSet.ConvertImageType(hImage, out HObject uint16, "uint2");
        using (uint16)
        {
            var unsupported = new List<OnnxResult> { new OnnxResult { basic = new ResultDataBasic
                { X1 = 1060, Y1 = 2060, X2 = 1300, Y2 = 2300, Label = 0 } } };
            settings.PostprocessYolo(uint16, ref unsupported, .01, 1000, 2000);
            Require(unsupported.Count == 1 && !unsupported[0].NeedleMeasurement.Success,
                "unsupported image depth is retained as failed NG instead of misreading its memory");
        }
        settings.BeautyNeedleDirectionAngle = 25;
        var wrongDirection = region.RunDeepLearning(hImage, .01);
        Require(wrongDirection.Count == 1 && !wrongDirection[0].NeedleMeasurement.Success,
            "orientation rejection remains failed NG in inference pipeline");
        settings.BeautyNeedleTipAngle = 10;
        settings.BeautyNeedleTipAngleTolerance = 20;
        bool badGeometryRejected = false;
        try { settings.PostprocessYolo(hImage, ref items, .01, 1000, 2000); }
        catch (InvalidOperationException) { badGeometryRejected = true; }
        Require(badGeometryRejected, "inconsistent angle configuration is rejected");
        region.Region.Dispose(); region.ReduceRegion.Dispose(); region.FinalRegion.Dispose();
    }
}
if (args.Length > 0 && File.Exists(args[0]))
{
    using var actual = Cv2.ImRead(args[0], ImreadModes.Grayscale);
    var boxes = args.Contains("--reported")
        ? new[] { new Rect2d(3681.5715, 3203.8215, 101.7141, 68.0713), new Rect2d(3913.7144, 3461.3215, 99.1428, 65.0713) }
        : new[] { new Rect2d(3450.25, 2943.46875, 97.5, 69.0625), new Rect2d(4081.0625, 4694.375, 99.875, 69.25) };
    if (Array.IndexOf(args, "--config") is int configIndex && configIndex >= 0 && args.Length > configIndex + 1)
    {
        using var config = JsonDocument.Parse(File.ReadAllText(args[configIndex + 1]));
        var regionJson = config.RootElement.GetProperty("LocalizationCellInfos")[0].GetProperty("HalconWindowInfo").GetProperty("Regions")[0];
        var region = JsonSerializer.Deserialize<RegionInfo>(regionJson.GetRawText());
        region.DeepLearningInfo.Processor = 0;
        region.DeepLearningInfo.LoadModel(region.DeepLearningInfo.ModelPath);
        HOperatorSet.ReadImage(out HObject inputImage, args[0]);
        using (inputImage)
        using (var cropImage = region.GetImagePart(inputImage))
        {
            var tensor = region.DeepLearningInfo.HObjectToDenseTensor(cropImage);
            var predictions = region.DeepLearningInfo.yolo.Predict(tensor,
                region.DeepLearningInfo.LabelInfoList.Select(l => l.Confidence).ToArray(), region.DeepLearningInfo.IOU);
            region.Restore(ref predictions);
            Console.WriteLine($"CONFIG crop=({region.X1},{region.Y1})-({region.X2},{region.Y2}), detections={predictions.Count}");
            var selected = predictions.Where(p => boxes.Any(b => Math.Abs((p.basic.X1 + p.basic.X2) / 2 - (b.X + b.Width / 2)) < 25
                && Math.Abs((p.basic.Y1 + p.basic.Y2) / 2 - (b.Y + b.Height / 2)) < 25)).ToArray();
            foreach (var p in selected) Console.WriteLine($"CONFIG BOX: ({p.basic.X1},{p.basic.Y1})-({p.basic.X2},{p.basic.Y2}), confidence={p.basic.Confidence}");
            boxes = selected.Select(p => new Rect2d(p.basic.X1, p.basic.Y1, p.basic.X2 - p.basic.X1, p.basic.Y2 - p.basic.Y1)).ToArray();
            if (args.Contains("--reported")) Require(boxes.Length == 2, "current model reproduces both reported detections");
        }
        region.Region.Dispose(); region.ReduceRegion.Dispose(); region.FinalRegion.Dispose();
    }
    for (int i = 0; i < boxes.Length; i++)
    {
        var trace = new List<string>();
        var result = BeautyNeedleInspector.Measure(actual, boxes[i], args.Contains("--reported")
            ? new NeedleGeometryConstraints { DirectionDegrees = -14 } : null, args.Contains("--trace") ? trace.Add : null);
        Console.WriteLine($"SAMPLE {i}: success={result.Success}, missing(px)={result.MissingLengthPixels:F3}, reason={result.FailureReason}, tip={result.ExpectedTip}, actual={result.ActualTip}");
        if (args.Contains("--reported"))
        {
            Require(result.Success, $"reported needle {i} has a valid measurement");
            var geometry = new NeedleGeometryConstraints { DirectionDegrees = -14 };
            var first = new Point2d(result.ExpectedTip.X - result.UpperStart.X, result.ExpectedTip.Y - result.UpperStart.Y);
            var second = new Point2d(result.ExpectedTip.X - result.LowerStart.X, result.ExpectedTip.Y - result.LowerStart.Y);
            Require(result.Success && geometry.Accepts(first, second), "real-image fitted sides still satisfy configured angles");
            Require(result.MissingLengthPixels < 30 && result.ExpectedTip.X > (i == 0 ? 3765 : 3995),
                "real-image measurement avoids the tail glare's false intersection");
            foreach (var (dx, dy) in new[] { (-.49, 0.0), (.49, 0.0), (0.0, -.49), (0.0, .49) })
            {
                var b2 = boxes[i];
                var jitterTrace = new List<string>();
                var changed = BeautyNeedleInspector.Measure(actual, new Rect2d(b2.X + dx, b2.Y + dy, b2.Width, b2.Height), geometry,
                    args.Contains("--trace") && i == 1 && dx > 0 ? jitterTrace.Add : null);
                Console.WriteLine($"  JITTER {dx:F2},{dy:F2}: {changed.Success}, missing={changed.MissingLengthPixels:F2}, {changed.FailureReason}");
                Require(changed.Success && Math.Abs(changed.MissingLengthPixels - result.MissingLengthPixels) < 5,
                    "subpixel detection-box offsets must not break real needle measurement");
                foreach (var message in jitterTrace.Where(t => t.StartsWith("pass:") || t.StartsWith("attempt:") || t.StartsWith("candidates:")))
                    Console.WriteLine("    " + message);
            }
        }
        foreach (var group in trace.Where(v => v.StartsWith("pair rejected:")).GroupBy(v => v))
            Console.WriteLine($"  {group.Key}: {group.Count()}");
        foreach (var line in trace.Where(v => !v.StartsWith("pair rejected:") &&
            (!v.StartsWith("line:") || args.Contains("--trace-lines")))) Console.WriteLine("  " + line);
        using var view = new Mat();
        Cv2.CvtColor(actual, view, ColorConversionCodes.GRAY2BGR);
        BeautyNeedleInspector.DrawMeasurement(view, result);
        var b = boxes[i];
        using var crop = view[new Rect((int)b.X - 40, (int)b.Y - 40, (int)b.Width + 80, (int)b.Height + 80)];
        using var enlarged = crop.Resize(new Size(crop.Width * 4, crop.Height * 4));
        Cv2.ImWrite(Path.Combine(Path.GetTempPath(), $"381_needle_measurement_{i}.png"), enlarged);
    }
}
Console.WriteLine($"PASS {passed} beauty needle checks; FAIL {failed}.");
if (failed > 0) throw new Exception($"{failed} checks failed.");

void Require(bool condition, string name)
{
    if (!condition) { Console.WriteLine("FAIL " + name); failed++; }
    else passed++;
}
OnnxResult Item(int label, double? missing) => new()
{
    basic = new ResultDataBasic { X1 = 10, Y1 = 20, X2 = 110, Y2 = 100, Label = label, Confidence = .9f },
    NeedleMeasurement = missing.HasValue ? new NeedleMeasurement { Success = true, MissingLengthPixels = missing.Value }
        : label == 0 ? NeedleMeasurement.Failed("test") : null
};
NeedleGeometryConstraints Geometry(double direction = 0) => new()
{
    DirectionDegrees = (direction + 540) % 360 - 180
};
Point2d Direction(double angle) => new(Math.Cos(angle * Math.PI / 180), Math.Sin(angle * Math.PI / 180));
Mat Needle(double missing, double angle)
{
    var image = new Mat(360, 360, MatType.CV_8UC1, Scalar.All(180));
    // 理论尖端(280,180)，两条直边交点不随截断位置变化。
    var contour = new[] { new Point(80, 100), new Point((int)(280 - missing), (int)(180 - missing * .4)),
        new Point((int)(280 - missing), (int)(180 + missing * .4)), new Point(80, 260) };
    Cv2.FillConvexPoly(image, contour, Scalar.All(35));
    if (angle == 0) return image;
    using var rotation = Cv2.GetRotationMatrix2D(new Point2f(180, 180), angle, 1);
    var rotated = new Mat();
    Cv2.WarpAffine(image, rotated, rotation, image.Size(), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(180));
    image.Dispose();
    return rotated;
}
sealed class FixedYolo(float x1, float y1, float x2, float y2) : IYoloBase
{
    public string[] labels { get; set; } = new[] { "ng", "other" };
    public string version { get; set; } = "yolov8|yolov11";
    public int tensorH { get; set; } = 180;
    public int tensorW { get; set; } = 180;
    public List<OnnxResult> Predict(DenseTensor<float> tensor, float[] confidences, float iouThreshold = .3f)
        => new() { new OnnxResult { basic = new ResultDataBasic
            { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Label = 0, Confidence = .9f } } };
}
