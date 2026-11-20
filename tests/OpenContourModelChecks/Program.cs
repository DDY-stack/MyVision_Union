using HalconDotNet;
using Models.Structures;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.RegionConfigViewModel;
using System.IO;
using System.Reflection;

internal static class Program
{
    private static int assertions;

    [STAThread]
    private static void Main()
    {
        try { Run(); }
        catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    }

    private static void Run()
    {
        string temporary = Path.Combine(Path.GetTempPath(), "MyVisionOpenContourChecks-" + Guid.NewGuid().ToString("N"));
        string previousProject = GlobalData.Instance.ProjectSelected;
        try
        {
            // GetModelsDirectory accepts a rooted project path. Keep every generated model
            // and sidecar in a unique system-temporary directory, outside user projects.
            GlobalData.Instance.ProjectSelected = temporary;
            Require(Path.GetFullPath(TemplateMatchingInfo.GetModelsDirectory()) == Path.Combine(temporary, "Models"),
                "test model directory is isolated");
            CheckModelRoundTrip();
            CheckEditorState();
            Console.WriteLine($"PASS open contour model integration, {assertions} assertions.");
        }
        finally
        {
            GlobalData.Instance.ProjectSelected = previousProject;
            string resolved = Path.GetFullPath(temporary);
            string temporaryRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (resolved.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(resolved).StartsWith("MyVisionOpenContourChecks-", StringComparison.Ordinal)
                && Directory.Exists(resolved))
                Directory.Delete(resolved, true);
        }
    }

    private static void CheckModelRoundTrip()
    {
        HOperatorSet.GenRegionPolygonFilled(out HObject region,
            new HTuple(60, 60, 120, 120, 200, 200, 60), new HTuple(70, 180, 180, 125, 125, 70, 70));
        using (region)
        using (HObject image = Image(region))
        {
            HOperatorSet.GenContourRegionXld(region, out HObject contours, "border_holes");
            using (contours)
            {
                var original = ReadPaths(contours);
                Require(original.Count > 0, "region converts to border contours");
                var edited = TemplateContourEditor.Erase(original, 60, 105, 60, 115, 7, false);
                Require(edited.Count > 0 && edited.Any(IsOpen), "erasing converted closed border produces an open path");
                using (HObject xld = Build(edited))
                {
                    // WriteObject serializes XLD coordinates at float precision. Preserve
                    // all vertices and gaps within 1e-5 px rather than requiring bit equality.
                    var nativePaths = ReadPaths(xld);
                    TemplateMatchingInfo model = NewModel("edited");
                    TemplateMatchingInfo loaded = NewModel("fresh");
                    TemplateMatchingInfo closed = NewModel("closed");
                    try
                    {
                        Require(model.CreateModel(image, null, out string error, useXld: true, modelContours: xld),
                            "create model directly from edited XLD: " + error);
                        Require(model.IsOpenContour && TemplateMatchingInfo.IsXldValid(model.TemplateContours),
                            "model retains edited source contours");
                        CheckPose(model.Find(image), model.OriginRow, model.OriginCol, "self match");
                        HOperatorSet.VectorAngleToRigid(0, 0, 0, 23, 31, 0, out HTuple transform);
                        using (transform)
                        {
                            HOperatorSet.AffineTransImage(image, out HObject shifted, transform, "constant", "false");
                            using (shifted)
                            {
                                TemplateMatchResult result = model.Find(shifted);
                                CheckPose(result, model.OriginRow + 23, model.OriginCol + 31, "translated match");
                                Require(Math.Abs(result.OffsetRow - 23) < 0.75 && Math.Abs(result.OffsetCol - 31) < 0.75,
                                    "translated offsets use template reference pose");
                            }
                        }

                        Require(model.SaveModel(image, out error), "save edited model and sidecars: " + error);
                        string savedModel = TemplateMatchingInfo.ToFullPath(model.ModelPath);
                        string savedContour = TemplateMatchingInfo.ToFullPath(model.ContourPath);
                        Console.WriteLine("Saved companion files: " + string.Join(", ", Directory.GetFiles(TemplateMatchingInfo.GetModelsDirectory()).Select(Path.GetFileName)));
                        Require(File.Exists(savedContour) && File.Exists(TemplateMatchingInfo.ToFullPath(model.RegionPath)),
                            "edited contour and reference region files are saved");
                        Require(loaded.LoadModel(savedModel), "fresh object loads edited model");
                        Require(loaded.IsOpenContour && loaded.ContourPath == model.ContourPath,
                            "fresh load infers edited-contour state from sidecar");
                        Require(PathsEqual(nativePaths, ReadPaths(loaded.TemplateContours), 1e-5), "XLD sidecar preserves all vertices and gaps within 1e-5 px");
                        CheckPose(loaded.Find(image), model.OriginRow, model.OriginCol, "loaded model match");
                        Require(loaded.SaveModel(image, out error, overwriteExisting: true) && File.Exists(savedContour),
                            "saving a freshly loaded model preserves its XLD sidecar: " + error);
                        Require(savedContour.EndsWith(".xld.hobj", StringComparison.OrdinalIgnoreCase),
                            "canonical contour filename matches HALCON WriteObject extension");
                        loaded.ContourPath = savedContour[..^".hobj".Length];
                        loaded.TemplateContours.Dispose();
                        loaded.TemplateContours = new HObject();
                        loaded.EnsureContoursLoaded(forceReload: true);
                        Require(PathsEqual(nativePaths, ReadPaths(loaded.TemplateContours), 1e-5),
                            "legacy metadata without automatic .hobj extension resolves its actual file");
                        string legacyFile = Path.Combine(TemplateMatchingInfo.GetModelsDirectory(), "legacy.shm");
                        File.Copy(savedModel, legacyFile);
                        File.Copy(savedContour, Path.ChangeExtension(legacyFile, ".xld"));
                        Require(loaded.LoadModel(legacyFile) && loaded.IsOpenContour
                            && PathsEqual(nativePaths, ReadPaths(loaded.TemplateContours), 1e-5),
                            "legacy sidecar named exactly .xld remains readable");

                        Require(closed.CreateModel(image, region, out error, useXld: true), "create legacy region-border model: " + error);
                        Require(closed.SaveModel(image, out error), "save legacy model: " + error);
                        Require(loaded.LoadModel(TemplateMatchingInfo.ToFullPath(closed.ModelPath)), "switch from edited to legacy model");
                        Require(!loaded.IsOpenContour && !TemplateMatchingInfo.IsXldValid(loaded.TemplateContours)
                            && string.IsNullOrWhiteSpace(loaded.ContourPath), "legacy model switch clears stale contours and flag");

                        string bareModel = Path.Combine(TemplateMatchingInfo.GetModelsDirectory(), "bare.shm");
                        HOperatorSet.WriteShapeModel(model.ModelID, bareModel);
                        Require(loaded.LoadModel(savedModel) && loaded.LoadModel(bareModel), "switch to a model with no companion files");
                        Require(!loaded.IsOpenContour && !TemplateMatchingInfo.IsXldValid(loaded.TemplateContours)
                            && string.IsNullOrWhiteSpace(loaded.ContourPath) && string.IsNullOrWhiteSpace(loaded.ImagePath)
                            && string.IsNullOrWhiteSpace(loaded.RegionPath), "missing companions do not reuse previous model data");

                        HOperatorSet.ReduceDomain(image, region, out HObject reduced);
                        using (reduced)
                        {
                            HOperatorSet.CreateNccModel(reduced, 1, -0.1, 0.2, "auto", "use_polarity", out HTuple ncc);
                            using (ncc)
                            {
                                try
                                {
                                    string nccFile = Path.Combine(TemplateMatchingInfo.GetModelsDirectory(), "gray.ncm");
                                    HOperatorSet.WriteNccModel(ncc, nccFile);
                                    string contourSuffix = Path.GetFileName(savedContour)["edited".Length..];
                                    File.Copy(savedContour, Path.Combine(TemplateMatchingInfo.GetModelsDirectory(), "gray" + contourSuffix));
                                    Require(loaded.LoadModel(savedModel) && loaded.LoadModel(nccFile), "switch from edited model to NCC");
                                    Require(loaded.ModelClass == ModelClass.ncc && !loaded.IsOpenContour
                                        && !TemplateMatchingInfo.IsXldValid(loaded.TemplateContours), "NCC switch ignores any unrelated XLD sidecar");
                                }
                                finally { HOperatorSet.ClearNccModel(ncc); }
                            }
                        }
                    }
                    finally { Release(model); Release(loaded); Release(closed); }
                }
            }
        }
    }

    private static void CheckEditorState()
    {
        var vm = new MakeTemplateViewModel();
        try
        {
            Field("windowReady").SetValue(vm, true);
            var first = new List<TemplateContourPath> { new(new[] { 10.25, 20.75, 35.125 }, new[] { 50.5, 60.125, 55.75 }) };
            Method("SetContourPaths").Invoke(vm, new object[] { first });
            Require(vm.IsContourEditing && !vm.IsRegionEditingAllowed, "editing activates XLD model mode");
            Require(PathsEqual(first, ReadPaths((HObject)Field("editedContours").GetValue(vm))),
                "editor stores exact subpixel source coordinates");
            Method("SetContourPaths").Invoke(vm, new object[] { new List<TemplateContourPath>() });
            Require(vm.IsContourEditing && !TemplateMatchingInfo.IsXldValid((HObject)Field("editedContours").GetValue(vm)),
                "empty edit remains active rather than falling back to a closed region");
            Method("SetContourPaths").Invoke(vm, new object[] { first });
            Require(vm.IsContourEditing && PathsEqual(first, ReadPaths((HObject)Field("editedContours").GetValue(vm))),
                "replacing empty contours restores source geometry");
        }
        finally { vm.OnDialogClosed(); Release(vm.Info); }
    }

    private static FieldInfo Field(string name) => typeof(MakeTemplateViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Missing editor field " + name);
    private static MethodInfo Method(string name) => typeof(MakeTemplateViewModel).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Missing editor method " + name);

    private static TemplateMatchingInfo NewModel(string name) => new()
    {
        ModelName = name, AngleStart = -10, AngleEnd = 10, MinScale = 1, MaxScale = 1,
        MinScore = 0.3, NumLevels = 1, Contrast = 15, Greediness = 0.7
    };

    private static HObject Image(HObject region)
    {
        HOperatorSet.GenImageConst(out HObject background, "byte", 320, 300);
        using (background)
        {
            HOperatorSet.PaintRegion(region, background, out HObject image, 220, "fill");
            return image;
        }
    }

    private static List<TemplateContourPath> ReadPaths(HObject contours)
    {
        var paths = new List<TemplateContourPath>();
        HOperatorSet.CountObj(contours, out HTuple count);
        using (count)
        for (int i = 1; i <= count.I; i++)
        {
            HOperatorSet.SelectObj(contours, out HObject one, i);
            using (one)
            {
                HOperatorSet.GetContourXld(one, out HTuple rows, out HTuple columns);
                using (rows) using (columns)
                    if (rows.Length >= 2) paths.Add(new TemplateContourPath(rows.ToDArr(), columns.ToDArr()));
            }
        }
        return paths;
    }

    private static HObject Build(IReadOnlyList<TemplateContourPath> paths)
    {
        HOperatorSet.GenEmptyObj(out HObject contours);
        try
        {
            foreach (var path in paths)
            {
                using var rows = new HTuple(path.Rows);
                using var columns = new HTuple(path.Columns);
                HOperatorSet.GenContourPolygonXld(out HObject one, rows, columns);
                using (one)
                {
                    HOperatorSet.ConcatObj(contours, one, out HObject next);
                    contours.Dispose();
                    contours = next;
                }
            }
            return contours;
        }
        catch { contours.Dispose(); throw; }
    }

    private static bool IsOpen(TemplateContourPath path) => Math.Abs(path.Rows[0] - path.Rows[^1])
        + Math.Abs(path.Columns[0] - path.Columns[^1]) > 1e-6;

    private static bool PathsEqual(IReadOnlyList<TemplateContourPath> a, IReadOnlyList<TemplateContourPath> b, double tolerance = 0)
        => a.Count == b.Count && a.Select((path, i) => path.Rows.Length == b[i].Rows.Length
            && path.Rows.Zip(b[i].Rows, (x, y) => Math.Abs(x - y) <= tolerance).All(equal => equal)
            && path.Columns.Zip(b[i].Columns, (x, y) => Math.Abs(x - y) <= tolerance).All(equal => equal)).All(equal => equal);

    private static void CheckPose(TemplateMatchResult result, double row, double col, string name)
    {
        Require(result.IsFound, name + " finds edited template: " + result.Message);
        Require(Math.Abs(result.Row - row) < 0.75 && Math.Abs(result.Column - col) < 0.75 && Math.Abs(result.Angle) < 0.5,
            name + " preserves expected pose");
        result.DisposeDefects();
    }

    private static void Release(TemplateMatchingInfo model)
    {
        model.ClearModel();
        model.TemplateRegion.Dispose();
        model.TemplateContours.Dispose();
        model.ModelID.Dispose();
    }

    private static void Require(bool condition, string description)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException("FAIL " + description);
        Console.WriteLine("PASS " + description);
    }
}
