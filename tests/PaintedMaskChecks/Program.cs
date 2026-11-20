using HalconDotNet;
using MyVision.Models.Structures;
using System.Text.Json;
using static HalconDotNet.HDrawingObject;

int passed = 0;
HOperatorSet.GenRectangle1(out HObject outer, 10, 20, 39, 49);
HOperatorSet.GenRectangle1(out HObject hole, 17, 27, 32, 42);
HOperatorSet.Difference(outer, hole, out HObject donut);
HOperatorSet.GenRectangle1(out HObject island, 70, 75, 80, 90);
HOperatorSet.ConcatObj(donut, island, out HObject separateObjects);
using (outer) using (hole) using (donut) using (island) using (separateObjects)
{
    var painted = RoiInfo.FromPaintedRegion(separateObjects);
    Require(painted.IsReduce && painted.HasPaintedRegion, "painted ROI is a mask");
    using HObject rebuilt = painted.CreatePaintedRegion();
    HOperatorSet.Union1(separateObjects, out HObject expected);
    using (expected)
    {
        EqualRegion(expected, rebuilt, "disconnected regions and holes survive storage");
        var json = JsonSerializer.Serialize(painted);
        Require(json.Contains("\"PaintedRegion\"") && !json.Contains("HasPaintedRegion"), "only persistent painted data is serialized");
        var loaded = JsonSerializer.Deserialize<RoiInfo>(json);
        using HObject reloaded = loaded.CreatePaintedRegion();
        EqualRegion(expected, reloaded, "JSON preserves exact mask pixels");

        var legacyJson = $"{{\"IsReduce\":true,\"RoiType\":{(int)HDrawingObjectType.RECTANGLE1},\"RoiData\":[0,0,4,4]}}";
        var legacy = JsonSerializer.Deserialize<RoiInfo>(legacyJson);
        Require(!legacy.HasPaintedRegion && !JsonSerializer.Serialize(legacy).Contains("PaintedRegion"), "legacy ROI remains compatible and omits null painted data");
        HOperatorSet.GenRectangle1(out HObject rectangle, 0, 0, 4, 4);
        using (rectangle)
        {
            var regionInfo = new RegionInfo();
            using HObject actualUnion = regionInfo.UnionRegion(new List<RoiInfo> { legacy, loaded });
            HOperatorSet.Union2(rectangle, expected, out HObject expectedUnion);
            using (expectedUnion)
                EqualRegion(expectedUnion, actualUnion, "geometric and painted masks combine");

            using var addedDrawing = HDrawingObject.CreateDrawingObject(HDrawingObjectType.RECTANGLE1, 90, 90, 94, 94);
            var windowInfo = new HalconWindowInfo();
            windowInfo.ReduceRoiList.AddRange(new[] { legacy, loaded });
            windowInfo.DrawingObjList.Add(new RoiInfo(true, addedDrawing));
            var editing = windowInfo.GetReduceRoisForEditing();
            Require(editing.Count == 3 && editing.Contains(legacy) && editing.Contains(loaded),
                "adding a geometric mask preserves saved geometric and painted masks");
        }

        var cropInfo = new RegionInfo();
        cropInfo.RegionRois.Add(new RoiInfo(false, HDrawingObjectType.RECTANGLE1, new List<double> { 100, 200, 199, 299 }, null));
        cropInfo.ReduceRois.Add(loaded);
        HOperatorSet.GenImageConst(out HObject zero, "byte", 400, 300);
        using (zero)
        {
            HOperatorSet.ScaleImage(zero, out HObject source, 1, 210);
            using (source)
            using (HObject crop = cropInfo.GetImagePart(source))
            {
                HOperatorSet.GetGrayval(crop, 10, 20, out HTuple maskedGray);
                HOperatorSet.GetGrayval(crop, 22, 35, out HTuple holeGray);
                using (maskedGray) using (holeGray)
                    Require(maskedGray.I == 114 && holeGray.I == 210, "mask remains in crop coordinates and preserves holes");
                HOperatorSet.GenRectangle1(out HObject fullImagePoint, 110, 220, 110, 220);
                using (fullImagePoint)
                {
                    HOperatorSet.Intersection(cropInfo.FinalRegion, fullImagePoint, out HObject maskedPoint);
                    using (maskedPoint)
                        Require(Area(maskedPoint) == 0, "cropping moves local masks to their source image offset");
                }
                using HObject preview = cropInfo.ApplyReduceOnCroppedImage(crop);
                HOperatorSet.GetGrayval(preview, 70, 75, out HTuple islandGray);
                using (islandGray)
                    Require(islandGray.I == 114, "painted mask applies to the cropped preview");
            }
        }
        cropInfo.Region.Dispose();
        cropInfo.ReduceRegion.Dispose();
        cropInfo.FinalRegion.Dispose();
    }
}

HOperatorSet.GenEmptyObj(out HObject noObjects);
using (noObjects)
{
    var empty = RoiInfo.FromPaintedRegion(noObjects);
    using HObject rebuiltEmpty = empty.CreatePaintedRegion();
    Require(empty.HasPaintedRegion && Area(rebuiltEmpty) == 0, "empty object round trip");
}
HOperatorSet.GenEmptyRegion(out HObject emptyRegion);
using (emptyRegion)
{
    var empty = RoiInfo.FromPaintedRegion(emptyRegion);
    using HObject rebuiltEmpty = empty.CreatePaintedRegion();
    Require(Area(rebuiltEmpty) == 0, "empty region round trip");
}

var invalid = new RoiInfo { PaintedRegion = new RegionRunInfo { Rows = new[] { 1 }, ColumnBegin = Array.Empty<int>(), ColumnEnd = new[] { 2 } } };
try
{
    using HObject unexpected = invalid.CreatePaintedRegion();
    throw new Exception("FAIL incomplete run data was accepted");
}
catch (InvalidOperationException)
{
    Require(true, "incomplete run data is rejected");
}

using (var contour = HDrawingObject.CreateDrawingObject(HDrawingObjectType.XLD_CONTOUR, new double[] { 0, 0, 5, 0 }, new double[] { 0, 5, 5, 0 }))
{
    using HTuple drawingType = contour.GetDrawingObjectParams("type");
    Require(RoiInfo.TryFromDrawingObject(contour, out var contourRoi) && contourRoi.RoiType == HDrawingObjectType.XLD_CONTOUR, $"HALCON contour type '{drawingType.S}' is captured");
}

Console.WriteLine($"PASS {passed} painted mask checks.");

void Require(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL " + name);
    Console.WriteLine("PASS " + name);
    passed++;
}

void EqualRegion(HObject expected, HObject actual, string name)
{
    HOperatorSet.SymmDifference(expected, actual, out HObject difference);
    using (difference)
        Require(Area(difference) == 0, name);
}

static double Area(HObject region)
{
    HOperatorSet.AreaCenter(region, out HTuple area, out HTuple row, out HTuple column);
    using (area) using (row) using (column)
        return area.Length == 0 ? 0 : area.TupleSum().D;
}
