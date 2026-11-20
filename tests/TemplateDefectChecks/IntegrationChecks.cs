using HalconDotNet;
using Models.Structures;
using System.Reflection;
using System.Text.Json;
using static TestImages;

internal static class IntegrationChecks
{
    private static readonly MethodInfo InspectDefects = typeof(TemplateMatchingInfo)
        .GetMethod("InspectDefects", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("TemplateMatchingInfo.InspectDefects was not found.");
    private static int assertions;

    internal static void Run()
    {
        CheckConfiguration();
        foreach (string polarity in new[] { "light", "dark" })
        {
            CheckOldGraySettings(polarity);
            CheckParameterWiring(polarity);
            CheckDetectionSwitches(polarity);
        }
        Console.WriteLine($"PASS TemplateMatchingInfo integration, {assertions} assertions.");
    }

    private static void CheckConfiguration()
    {
        TemplateMatchingInfo fresh = new();
        TemplateMatchingInfo legacy = null;
        TemplateMatchingInfo restored = null;
        try
        {
            Require(fresh.DefectMeanSize == 15 && fresh.DefectOffset == 30
                && fresh.DefectSearchMargin == 10 && fresh.DefectAutoPatch && fresh.DefectPatchRatio == 0.75,
                "new extraction settings have expected defaults");
            Require(fresh.DefectDetectMissing && fresh.DefectDetectExtra,
                "both defect channels are enabled by default");
            legacy = JsonSerializer.Deserialize<TemplateMatchingInfo>(
                "{\"DefectMissingGray\":32,\"DefectExtraGray\":201,\"DefectPatchGray\":123,"
                + "\"DefectMeanSize\":25,\"DefectOffset\":12,\"DefectMissingArea\":7,\"DefectFatArea\":8,\"DefectPolarity\":\"light\"}");
            Require(legacy.DefectMissingGray == 32 && legacy.DefectExtraGray == 201 && legacy.DefectPatchGray == 123,
                "old fixed-gray JSON remains readable");
            Require(legacy.DefectMeanSize == 25 && legacy.DefectOffset == 12
                && legacy.DefectMissingArea == 7 && legacy.DefectFatArea == 8 && legacy.DefectPolarity == "light",
                "existing area and dynamic parameters survive old JSON");
            Require(legacy.DefectAutoPatch && legacy.DefectSearchMargin == 10 && legacy.DefectPatchRatio == 0.75,
                "absent new JSON fields receive defaults");
            Require(legacy.DefectDetectMissing && legacy.DefectDetectExtra,
                "old JSON without detection switches keeps both channels enabled");
            legacy.DefectAutoPatch = false;
            legacy.DefectSearchMargin = 18;
            legacy.DefectPatchRatio = 0.82;
            legacy.DefectDetectMissing = false;
            legacy.DefectDetectExtra = false;
            restored = JsonSerializer.Deserialize<TemplateMatchingInfo>(JsonSerializer.Serialize(legacy));
            Require(!restored.DefectAutoPatch && restored.DefectSearchMargin == 18 && restored.DefectPatchRatio == 0.82
                && restored.DefectMeanSize == 25 && restored.DefectOffset == 12,
                "new extraction settings survive JSON round-trip");
            Require(!restored.DefectDetectMissing && !restored.DefectDetectExtra,
                "disabled detection switches survive JSON round-trip");
        }
        finally
        {
            Release(fresh);
            Release(legacy);
            Release(restored);
        }
    }

    private static void CheckOldGraySettings(string polarity)
    {
        using HObject template = Glyph();
        using HObject complete = Image(template, polarity);
        using HObject gap = Rectangle(68, 70, 72, 74);
        using HObject dirt = Rectangle(90, 90, 94, 94);
        using HObject notched = Paint(complete, gap, Background(polarity));
        using HObject defective = Paint(notched, dirt, Ink(polarity));
        TemplateMatchingInfo model = CreateModel(template, polarity);
        try
        {
            foreach (int gray in new[] { 0, 80, 180, 255 })
            {
                model.DefectMissingGray = gray;
                model.DefectExtraGray = 255 - gray;
                model.DefectPatchGray = Math.Min(254, gray);
                TemplateMatchResult result = Inspect(model, defective);
                try
                {
                    TemplateMatchHit hit = result.Hits[0];
                    Require(result.DefectChecked && !result.IsOk && hit.MissingArea == 25 && hit.FatArea == 25,
                        polarity + ": area and NG status ignore old gray settings");
                    Require(EqualRegions(gap, hit.MissingRegion) && EqualRegions(dirt, hit.FatRegion),
                        polarity + ": defect pixels ignore old gray settings");
                }
                finally { result.DisposeDefects(); }
            }
        }
        finally { Release(model); }
    }

    private static void CheckParameterWiring(string polarity)
    {
        using HObject wideTemplate = Rectangle(60, 60, 140, 140);
        using HObject wideImage = Image(wideTemplate, polarity);
        TemplateMatchingInfo wideModel = CreateModel(wideTemplate, polarity);
        try
        {
            wideModel.DefectAutoPatch = false;
            TemplateMatchResult dynamicOnly = Inspect(wideModel, wideImage);
            try
            {
                Require(dynamicOnly.DefectChecked && !dynamicOnly.IsOk && dynamicOnly.Hits[0].MissingArea > 0,
                    polarity + ": disabling automatic completion exposes wide-stroke center Missing");
            }
            finally { dynamicOnly.DisposeDefects(); }
            wideModel.DefectAutoPatch = true;
            TemplateMatchResult completed = Inspect(wideModel, wideImage);
            try
            {
                Require(completed.DefectChecked && completed.IsOk && completed.Hits[0].MissingArea == 0
                    && completed.Hits[0].FatArea == 0,
                    polarity + ": enabling automatic completion is wired to live inspection");
            }
            finally { completed.DisposeDefects(); }
        }
        finally { Release(wideModel); }

        using HObject template = Glyph();
        using HObject complete = Image(template, polarity);
        using HObject protrusion = Rectangle(85, 119, 89, 121);
        using HObject enlarged = Paint(complete, protrusion, Ink(polarity));
        TemplateMatchingInfo model = CreateModel(template, polarity);
        try
        {
            model.DefectSearchMargin = 0;
            TemplateMatchResult limited = Inspect(model, enlarged);
            try
            {
                Require(limited.IsOk && limited.Hits[0].FatArea == 0,
                    polarity + ": zero search margin excludes pixels outside template hull");
            }
            finally { limited.DisposeDefects(); }
            model.DefectSearchMargin = 10;
            TemplateMatchResult expanded = Inspect(model, enlarged);
            try
            {
                Require(!expanded.IsOk && expanded.Hits[0].FatArea == 15
                    && EqualRegions(protrusion, expanded.Hits[0].FatRegion),
                    polarity + ": increased search margin detects nearby protrusion");
            }
            finally { expanded.DisposeDefects(); }
        }
        finally { Release(model); }
    }

    private static void CheckDetectionSwitches(string polarity)
    {
        using HObject template = Glyph();
        using HObject complete = Image(template, polarity);
        using HObject gap = Rectangle(68, 70, 72, 74);
        using HObject dirt = Rectangle(90, 90, 94, 94);
        using HObject onlyMissing = Paint(complete, gap, Background(polarity));
        using HObject onlyExtra = Paint(complete, dirt, Ink(polarity));
        using HObject mixed = Paint(onlyMissing, dirt, Ink(polarity));
        TemplateMatchingInfo model = CreateModel(template, polarity);
        try
        {
            foreach (bool detectMissing in new[] { true, false })
            foreach (bool detectExtra in new[] { true, false })
            {
                model.DefectDetectMissing = detectMissing;
                model.DefectDetectExtra = detectExtra;
                TemplateMatchResult result = Inspect(model, mixed);
                try
                {
                    TemplateMatchHit hit = result.Hits[0];
                    Require(hit.MissingArea == (detectMissing ? 25 : 0)
                        && (detectMissing ? EqualRegions(gap, hit.MissingRegion) : IsEmpty(hit.MissingRegion)),
                        polarity + ": Missing switch controls both area and region");
                    Require(hit.FatArea == (detectExtra ? 25 : 0)
                        && (detectExtra ? EqualRegions(dirt, hit.FatRegion) : IsEmpty(hit.FatRegion)),
                        polarity + ": Extra switch controls both area and region");
                    Require(result.DefectChecked && result.IsOk == (!detectMissing && !detectExtra),
                        polarity + ": only enabled channels affect NG and both disabled finish with no defects");
                    Require(result.IsFound && hit.Row == model.OriginRow && hit.Column == model.OriginCol
                        && hit.Angle == 0 && hit.Scale == 1 && hit.Score == 1,
                        polarity + ": defect switches preserve matched pose and score");
                }
                finally { result.DisposeDefects(); }
            }

            model.DefectDetectMissing = false;
            model.DefectDetectExtra = true;
            TemplateMatchResult ignoredMissing = Inspect(model, onlyMissing);
            try
            {
                Require(ignoredMissing.IsOk && ignoredMissing.DefectChecked
                    && ignoredMissing.Hits[0].MissingArea == 0 && ignoredMissing.Hits[0].FatArea == 0
                    && IsEmpty(ignoredMissing.Hits[0].MissingRegion),
                    polarity + ": isolated Missing is OK when Missing detection is disabled");
            }
            finally { ignoredMissing.DisposeDefects(); }

            model.DefectDetectMissing = true;
            model.DefectDetectExtra = false;
            TemplateMatchResult ignoredExtra = Inspect(model, onlyExtra);
            try
            {
                Require(ignoredExtra.IsOk && ignoredExtra.DefectChecked
                    && ignoredExtra.Hits[0].MissingArea == 0 && ignoredExtra.Hits[0].FatArea == 0
                    && IsEmpty(ignoredExtra.Hits[0].FatRegion),
                    polarity + ": isolated Extra is OK when Extra detection is disabled");
            }
            finally { ignoredExtra.DisposeDefects(); }

            model.DefectDetectMissing = true;
            model.DefectDetectExtra = true;
            TemplateMatchResult reused = Inspect(model, mixed);
            try
            {
                HObject previousMissing = reused.Hits[0].MissingRegion;
                HObject previousExtra = reused.Hits[0].FatRegion;
                model.DefectDetectMissing = false;
                model.DefectDetectExtra = false;
                model.TemplateRegion.Dispose();
                model.TemplateRegion = new HObject();
                InspectDefects.Invoke(model, new object[] { mixed, reused });
                Require(reused.IsFound && reused.IsOk && reused.DefectChecked
                    && reused.Hits[0].MissingArea == 0 && reused.Hits[0].FatArea == 0
                    && IsEmpty(reused.Hits[0].MissingRegion) && IsEmpty(reused.Hits[0].FatRegion),
                    polarity + ": both disabled bypass template validation and clear previous defect results");
                Require(!previousMissing.IsInitialized() && !previousExtra.IsInitialized(),
                    polarity + ": both disabled dispose regions from a reused NG result");
            }
            finally { reused.DisposeDefects(); }
        }
        finally { Release(model); }
    }

    private static bool IsEmpty(HObject region) => region == null || !region.IsInitialized() || Area(region) == 0;

    private static TemplateMatchingInfo CreateModel(HObject template, string polarity)
    {
        var model = new TemplateMatchingInfo
        {
            DefectPolarity = polarity,
            DefectMeanSize = 21,
            DefectOffset = 8,
            DefectSearchMargin = 10,
            DefectAutoPatch = true,
            DefectPatchRatio = 0.6,
            DefectEdge = 0,
            DefectMissingArea = 1,
            DefectFatArea = 1,
            IsDefectMode = true,
        };
        model.TemplateRegion.Dispose();
        model.TemplateRegion = CopyRegion(template);
        HOperatorSet.AreaCenter(template, out HTuple area, out HTuple row, out HTuple col);
        using (area) using (row) using (col)
        {
            model.OriginRow = row.D;
            model.OriginCol = col.D;
        }
        return model;
    }

    private static TemplateMatchResult Inspect(TemplateMatchingInfo model, HObject image)
    {
        // Matching is deterministic here: use an identity pose and exercise the actual
        // TemplateMatchingInfo inspection entry point, including alignment and NG results.
        var result = new TemplateMatchResult
        {
            IsFound = true,
            IsOk = true,
            Hits = new List<TemplateMatchHit>
            {
                new() { Row = model.OriginRow, Column = model.OriginCol, Angle = 0, Scale = 1, Score = 1 }
            }
        };
        try
        {
            InspectDefects.Invoke(model, new object[] { image, result });
            return result;
        }
        catch
        {
            result.DisposeDefects();
            throw;
        }
    }

    private static void Release(TemplateMatchingInfo model)
    {
        model?.TemplateRegion.Dispose();
        model?.ModelID.Dispose();
    }

    private static void Require(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException("FAIL " + message);
    }
}
