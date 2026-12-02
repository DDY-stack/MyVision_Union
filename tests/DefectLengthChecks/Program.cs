using MyVision.Models.Structures;
using OnnxLibary;
using OnnxLibary.Yolo;
using OpenCvSharp;
using System.Text.Json;
using LabelInfo = MyVision.Models.Structures.LabelInfo;

int checks = 0;
void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    checks++;
}

bool Retained(LabelInfo label, float width = 3, float height = 4, double resolution = .1)
{
    var settings = new DeepLearningInfo();
    settings.LabelInfoList.Add(label);
    var items = new List<OnnxResult> { new() { basic = new() { X2 = width, Y2 = height } } };
    settings.Filtering(ref items, resolution);
    return items.Count == 1;
}

// Exercise every enabled subset against every subset of exceeded dimensions.
for (int enabled = 0; enabled < 8; enabled++)
{
    for (int exceeded = 0; exceeded < 8; exceeded++)
    {
        var label = new LabelInfo
        {
            IsDiagonalThreshold = (enabled & 1) != 0, DiagonalThreshold = (exceeded & 1) != 0 ? 4.9 : 5.1,
            IsWidthThreshold = (enabled & 2) != 0, WidthThreshold = (exceeded & 2) != 0 ? 2.9 : 3.1,
            IsHeightThreshold = (enabled & 4) != 0, HeightThreshold = (exceeded & 4) != 0 ? 3.9 : 4.1
        };
        Require(Retained(label, resolution: 1) == (enabled == 0 || (enabled & exceeded) != 0),
            $"OR filtering: enabled {enabled}, exceeded {exceeded}");
    }
    var equal = new LabelInfo
    {
        IsDiagonalThreshold = (enabled & 1) != 0, DiagonalThreshold = 5,
        IsWidthThreshold = (enabled & 2) != 0, WidthThreshold = 3,
        IsHeightThreshold = (enabled & 4) != 0, HeightThreshold = 4
    };
    Require(Retained(equal, resolution: 1) == (enabled == 0), "equality alone never triggers an enabled length filter");
}

for (int measure = 0; measure < 3; measure++)
{
    var old = JsonSerializer.Deserialize<LabelInfo>(
        $"{{\"LengthThreshold\":0.35,\"IsLengthThreshold\":true,\"LengthMeasure\":{measure}}}")!;
    Require(old.IsDiagonalThreshold == (measure == 0) && old.IsWidthThreshold == (measure == 1)
        && old.IsHeightThreshold == (measure == 2), "legacy selected measure migrated");
    Require(Retained(old) == (measure != 1), "legacy filtering retained");
    var restored = JsonSerializer.Deserialize<LabelInfo>(JsonSerializer.Serialize(old))!;
    Require(Retained(restored) == (measure != 1), "migrated save/reload retained");
    old.IsDiagonalThreshold = old.IsWidthThreshold = old.IsHeightThreshold = false;
    restored = JsonSerializer.Deserialize<LabelInfo>(JsonSerializer.Serialize(old))!;
    Require(Retained(restored, 0, 0), "explicitly disabling migrated settings survives reload");
}
Require(!JsonSerializer.Deserialize<LabelInfo>("{}")!.IsDiagonalThreshold, "default has no length filter");
var combined = new LabelInfo("ng")
{
    IsDiagonalThreshold = true, DiagonalThreshold = .49,
    IsWidthThreshold = true, WidthThreshold = .29,
    IsHeightThreshold = true, HeightThreshold = .39
};
var reloaded = JsonSerializer.Deserialize<LabelInfo>(JsonSerializer.Serialize(combined))!;
Require(Retained(reloaded), "three enabled thresholds survive reload and use mm");
Require(Retained(reloaded, -3, -4), "reversed coordinates use absolute dimensions");
reloaded.IsAreaThreshold = true;
reloaded.AreaThreshold = .13;
Require(!Retained(reloaded), "area threshold still combines with length conditions");
reloaded.AreaThreshold = .11;
Require(Retained(reloaded), "area and OR length conditions can pass together");

var countSettings = new DeepLearningInfo();
var scratch = new LabelInfo("scratch") { LabelName = "NG", IsCountThreshold = true, CountThreshold = 2,
    IsAreaThreshold = true, AreaThreshold = 2 };
var spot = new LabelInfo("spot") { LabelName = "NG", IsCountThreshold = true, CountThreshold = 1 };
countSettings.LabelInfoList.Add(scratch);
countSettings.LabelInfoList.Add(spot);
countSettings.LabelInfoList.Add(new LabelInfo("other") { CountThreshold = 5 });
OnnxResult Box(int label, float width = 2) => new() { basic = new() { Label = label, X2 = width, Y2 = 1 } };
var firstSpot = Box(1);
var secondSpot = Box(1);
var other = Box(2);
var counted = new List<OnnxResult> { Box(0), firstSpot, Box(0, 1), other, Box(0), secondSpot };
countSettings.Filtering(ref counted);
Require(counted.SequenceEqual(new[] { firstSpot, other, secondSpot }),
    "count by model class after area filtering: equality clears scratches, all spots above their limit and unchecked classes remain");
var savedCount = JsonSerializer.Deserialize<LabelInfo>(JsonSerializer.Serialize(scratch))!;
Require(savedCount.IsCountThreshold && savedCount.CountThreshold == 2, "class count settings survive reload");
var oldCount = JsonSerializer.Deserialize<LabelInfo>("{}")!;
Require(!oldCount.IsCountThreshold && oldCount.CountThreshold == 0, "old projects have count filtering disabled");

countSettings.AlgorithmIndex = 2;
counted = new() { firstSpot };
countSettings.Filtering(ref counted);
Require(counted.SequenceEqual(new[] { firstSpot }), "non-YOLO detector ignores the class count limit");

const string oldInferenceRegion = """
    { "ModeIndex": 1, "IsRun": true, "DeepLearningInfo": {
        "AlgorithmIndex": 0, "IsBeautyNeedlePatch": true, "BeautyNeedleLabelIndex": 0,
        "BeautyNeedleLengthThreshold": 0.05, "BeautyNeedleDirectionAngle": -10, "BeautyNeedleAxisTolerance": 8,
        "BeautyNeedleTipAngle": 45, "BeautyNeedleTipAngleTolerance": 10,
        "LabelInfoList": [ { "Name": "scratch", "IsWidthThreshold": true, "WidthThreshold": 0.3,
                              "IsCountThreshold": true, "CountThreshold": 1 } ]
    } }
    """;
var legacyRegion = JsonSerializer.Deserialize<RegionInfo>(oldInferenceRegion)!;
string savedRegion = JsonSerializer.Serialize(legacyRegion);
Require(!savedRegion.Contains("BeautyNeedle", StringComparison.Ordinal), "saving an old inference region drops all retired settings");
foreach (var region in new[] { legacyRegion, JsonSerializer.Deserialize<RegionInfo>(savedRegion)! })
{
    Require(region.ModeIndex == 1 && region.IsRun && region.DeepLearningInfo.AlgorithmIndex == 0,
        "the old recipe remains an enabled YOLO inference region");
    var boxes = new List<OnnxResult> { Box(0, 1), Box(0, 4) };
    region.DeepLearningInfo.Filtering(ref boxes, .1);
    Require(boxes.Count == 0, "a single over-width defect stays within the ordinary count limit");
    var firstWide = Box(0, 4);
    var secondWide = Box(0, 5);
    boxes = new() { firstWide, Box(0, 1), secondWide };
    region.DeepLearningInfo.Filtering(ref boxes, .1);
    Require(boxes.SequenceEqual(new[] { firstWide, secondWide }), "only ordinary over-width defects contribute to NG");
    Require(region.DeepLearningInfo.BuildResultLabelMessage(firstWide, true).Contains("w=0.4000mm"),
        "the old recipe displays the generic calibrated defect width");
}

var displaySettings = new DeepLearningInfo();
displaySettings.LabelInfoList.Add(combined);
var displayed = new List<OnnxResult> { new() { basic = new() { X2 = 3, Y2 = 4 } } };
displaySettings.Filtering(ref displayed, .1);
string text = displaySettings.BuildResultLabelMessage(displayed[0], true);
Require(text.Contains("diag=0.5000mm") && text.Contains("w=0.3000mm") && text.Contains("h=0.4000mm"),
    "display lists each enabled measurement in calibrated units");
combined.IsDiagonalThreshold = false;
combined.WidthThreshold = 0;
combined.HeightThreshold = 0;
displayed = new() { new() { basic = new() { Y2 = 4 } } };
displaySettings.Filtering(ref displayed, .1);
Require(displaySettings.BuildResultLabelMessage(displayed[0], true).Contains("h=0.4000mm"),
    "zero width does not erase displayed height");

// Skeleton geometry follows the reference project's sum of component main paths.
using var horizontal = new Mat(30, 40, MatType.CV_8UC1, Scalar.All(0));
Cv2.Line(horizontal, new Point(5, 10), new Point(15, 10), Scalar.All(1));
Require(Math.Abs(SegmentationSkeletonLength.MeasurePixels(horizontal) - 10) < 1e-9, "horizontal skeleton length");
Require(Cv2.CountNonZero(horizontal) == 11, "measurement does not mutate source mask");
using var diagonal = new Mat(30, 40, MatType.CV_8UC1, Scalar.All(0));
Cv2.Line(diagonal, new Point(5, 5), new Point(15, 15), Scalar.All(255));
Require(Math.Abs(SegmentationSkeletonLength.MeasurePixels(diagonal) - 10 * Math.Sqrt(2)) < 1e-9,
    "diagonal skeleton uses weighted pixel distance");
using var disconnected = horizontal.Clone();
Cv2.Line(disconnected, new Point(25, 20), new Point(30, 20), Scalar.All(1));
Require(Math.Abs(SegmentationSkeletonLength.MeasurePixels(disconnected) - 15) < 1e-9,
    "separate components contribute their own main path lengths");
using var branched = new Mat(40, 40, MatType.CV_8UC1, Scalar.All(0));
Cv2.Line(branched, new Point(5, 20), new Point(25, 20), Scalar.All(1));
Cv2.Line(branched, new Point(15, 10), new Point(15, 20), Scalar.All(1));
Require(Math.Abs(SegmentationSkeletonLength.MeasurePixels(branched) - 20) < 1,
    "branches use the main path instead of summing every branch");
using var touchingBoundary = new Mat(10, 40, MatType.CV_8UC1, Scalar.All(1));
double thickLength = SegmentationSkeletonLength.MeasurePixels(touchingBoundary);
Require(thickLength > 20 && thickLength < 40, "mask touching all box edges is thinned before measuring");
using var floatMask = new Mat();
horizontal.ConvertTo(floatMask, MatType.CV_32FC1);
Require(SegmentationSkeletonLength.MeasurePixels(floatMask) == 10, "float and byte masks share binary semantics");
using var empty = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(0));
Require(SegmentationSkeletonLength.MeasurePixels(empty) == 0 && SegmentationSkeletonLength.MeasurePixels(null) == 0,
    "empty and absent masks have no skeleton length");

var segmentation = new DeepLearningInfo { ModelTask = ModelTask.segment };
var segLabel = new LabelInfo("ng") { IsSegLengthThreshold = true, SegLengthThreshold = .9 };
segmentation.LabelInfoList.Add(segLabel);
List<OnnxResult> SegmentItems(Mat mask) => new() { new() { basic = new() { X2 = 1000, Y2 = 1000 }, mask = mask } };
var segmented = SegmentItems(horizontal);
segmentation.Filtering(ref segmented, .1);
Require(segmented.Count == 1 && Math.Abs(segmented[0].basic.DisplaySkeletonLength - 1) < 1e-9,
    "skeleton measurement uses source mask pixels and mm calibration, not box size");
Require(segmentation.BuildResultLabelMessage(segmented[0], true).Contains("skeleton=1.0000mm"), "result labels display skeleton length");
segLabel.SegLengthThreshold = 1;
segmented = SegmentItems(horizontal);
segmentation.Filtering(ref segmented, .1);
Require(segmented.Count == 0, "skeleton equality does not exceed the threshold");
segLabel.SegLengthThreshold = 2;
segmented = SegmentItems(horizontal);
segmentation.Filtering(ref segmented, .1);
Require(segmented.Count == 0, "short skeleton is filtered despite its large detection box");
segmented = SegmentItems(null);
segmentation.Filtering(ref segmented, .1);
Require(segmented.Count == 0, "missing mask never falls back to box diagonal for skeleton");
segmented = SegmentItems(empty);
segmentation.Filtering(ref segmented, .1);
Require(segmented.Count == 0, "empty segmentation does not exceed skeleton threshold");
segLabel.IsWidthThreshold = true;
segLabel.WidthThreshold = 99;
segmented = SegmentItems(horizontal);
segmentation.Filtering(ref segmented, .1);
Require(segmented.Count == 1, "box width can pass even when skeleton fails");
segLabel.WidthThreshold = 101;
segLabel.SegLengthThreshold = .9;
segmented = SegmentItems(horizontal);
segmentation.Filtering(ref segmented, .1);
Require(segmented.Count == 1, "skeleton can pass even when box width fails");
segLabel.IsAreaThreshold = true;
segLabel.AreaThreshold = 1;
segmented = SegmentItems(horizontal);
segmentation.Filtering(ref segmented, .1);
Require(segmented.Count == 0, "area filter still applies after skeleton OR length group");
var segRestored = JsonSerializer.Deserialize<LabelInfo>(JsonSerializer.Serialize(segLabel))!;
Require(segRestored.IsSegLengthThreshold && segRestored.SegLengthThreshold == .9, "skeleton settings persist and deep copy");
Require(!JsonSerializer.Deserialize<LabelInfo>("{}")!.IsSegLengthThreshold, "legacy projects have skeleton filter disabled");
segLabel.IsWidthThreshold = segLabel.IsAreaThreshold = false;
segmentation.ModelTask = ModelTask.detect;
segmented = SegmentItems(null);
segmentation.Filtering(ref segmented, .1);
Require(segmented.Count == 1 && !segmentation.BuildResultLabelMessage(segmented[0]).Contains("骨架"),
    "detection-only models ignore the segmentation skeleton option");

var segmentCount = new DeepLearningInfo { ModelTask = ModelTask.segment };
segmentCount.LabelInfoList.Add(new LabelInfo("ng") { IsCountThreshold = true, CountThreshold = 1,
    IsSegAreaThreshold = true, SegAreaThreshold = 5 });
segmented = SegmentItems(horizontal);
segmented.AddRange(SegmentItems(empty));
segmentCount.Filtering(ref segmented);
Require(segmented.Count == 0, "only masks passing segmentation area contribute to the class count");

Console.WriteLine($"Passed {checks} defect filtering checks.");
