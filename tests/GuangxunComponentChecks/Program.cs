using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HalconDotNet;
using MyVision.Models.Guangxun;
using MyVision.Models.Structures;

static class Program
{
    const int Mode = GuangxunToolInfo.Components;
    const int Width = 300, Height = 220;
    static readonly string[] Views = { "AN1", "AN2", "AN3", "DIANQIYUANJIAN1", "DIANQIYUANJIAN2" };
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine(message);
    }

    static void Main(string[] args)
    {
        string tmp = Directory.CreateTempSubdirectory("vision-component-").FullName;
        try
        {
            string package = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(AppContext.BaseDirectory, "Assets", "Guangxun", "Templates", "AN1_v8.npz");
            BuildViews(tmp);
            ExistingPackage(tmp, package);
        }
        finally { Directory.Delete(tmp, true); }
    }

    static void ExistingPackage(string tmp, string path)
    {
        using var model = new GuangxunToolInfo { Profile = "AN1", PackagePath = path };
        model.LoadModel(Mode);
        using var zip = ZipFile.OpenRead(path);
        using var json = JsonDocument.Parse(NativeNumpy.Read(zip, "manifest").Text());
        var boxes = json.RootElement.GetProperty("boxes");
        Check(boxes.GetArrayLength() == 274, "内置 AN1 包有 274 个元件");
        var target = boxes.EnumerateArray().Single(box => box.GetProperty("roi_id").GetString() == "AN1-P0095");
        int[] bounds = target.GetProperty("box").EnumerateArray().Select(v => v.GetInt32()).ToArray();
        string png = Path.Combine(tmp, "现场参考图.png");
        File.WriteAllBytes(png, NativeNumpy.Read(zip, "reference").Data);
        HOperatorSet.ReadImage(out var reference, png);
        using (reference)
        {
            var normal = model.Inspect(Mode, reference);
            Check(normal.IsOk && normal.MarkCount == 0, "AN1 原始参考图 274 个元件全部 OK");
            using var changed = Paint(reference, bounds, 0, 255, 0);
            HOperatorSet.GetImageSize(reference, out var w, out var h);
            using (w) using (h)
            {
                using var transform = new HTuple(new double[] { 1, 0, 12, 0, 1, 17, 0, 0, 1 });
                HOperatorSet.ProjectiveTransImageSize(changed, out var moved, transform, "nearest_neighbor", w.I + 17, h.I + 12, "false");
                using (moved)
                {
                    var result = model.Inspect(Mode, moved);
                    var mark = result.Marks.Single(m => m.Label.StartsWith("AN1-P0095"));
                    Check(!result.IsOk, $"原图增加模拟缺件并平移，{mark.Label}");
                    double error = (mark.Points[0] - new Point(bounds[0] + 17, bounds[1] + 12)).Length;
                    Check(error < 2, $"缺件标记映射到平移后原图，位置 {mark.Points[0]}，期望 ({bounds[0] + 17},{bounds[1] + 12})，误差 {error:F2} px，要求 < 2 px");
                }
            }
        }
        using var wrong = new GuangxunToolInfo { Profile = "AN2", PackagePath = path };
        ExpectFailure(() => wrong.LoadModel(Mode), "内置模板禁止跨视图使用");
    }

    static HObject Paint(HObject image, int[] box, int red, int green, int blue)
    {
        HOperatorSet.GenRectangle1(out var region, box[1], box[0], box[3] - 1, box[2] - 1);
        using (region)
        using (var color = new HTuple(new[] { red, green, blue }))
        {
            HOperatorSet.PaintRegion(region, image, out var changed, color, "fill");
            return changed;
        }
    }

    static void WritePng(string path, byte[] bgr)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr24, null, bgr, Width * 3)));
        using var output = File.Create(path);
        encoder.Save(output);
    }

    static void BuildViews(string tmp)
    {
        string okDir = Directory.CreateDirectory(Path.Combine(tmp, "独立OK")).FullName;
        var random = new Random(29384);
        var raw = new byte[Width * Height * 3];
        for (int i = 0; i < raw.Length; i += 3)
        {
            byte intensity = (byte)random.Next(38, 140);
            raw[i] = (byte)(intensity + 3);
            raw[i + 1] = intensity;
            raw[i + 2] = (byte)(intensity + 9);
        }
        string reference = Path.Combine(tmp, "参考图.png");
        WritePng(reference, raw);
        WritePng(Path.Combine(okDir, "OK2.png"), raw.Select(v => (byte)(v + 2)).ToArray());
        string json = Path.Combine(tmp, "检测框.json");
        int[] box = { 72, 65, 122, 102 };
        File.WriteAllText(json, JsonSerializer.Serialize(new
        {
            imageWidth = Width,
            imageHeight = Height,
            shapes = new[] { new { label = "component", shape_type = "rectangle", points = new[] { new[] { box[0], box[1] }, new[] { box[2], box[3] } } } }
        }));
        HOperatorSet.ReadImage(out var image, reference);
        string heldOut = Path.Combine(tmp, "未参与建模.png");
        WritePng(heldOut, raw.Select(v => (byte)(v + 4)).ToArray());
        HOperatorSet.ReadImage(out var normalSample, heldOut);
        using var sample = normalSample;
        using (image)
        using (var defect = Paint(image, box, 0, 240, 0))
            foreach (string view in Views)
            {
                using var model = new GuangxunToolInfo { Profile = view };
                string package = Path.Combine(tmp, view + ".npz");
                model.Build(Mode, new GuangxunBuildRequest { ReferencePath = reference, OkDirectory = okDir, AnnotationPath = json, OutputPath = package });
                model.PackagePath = package;
                Check(model.Inspect(Mode, sample).IsOk, view + " 原生建模并重载，独立正常判定 OK");
                Check(model.Inspect(Mode, defect).Marks.Single().Label.StartsWith(view + "-P0001"), view + " 原生重载模板可定位模拟缺件");
                if (view == "AN2") Silver(tmp, package, raw, image);
                if (view == "AN3") BoardAnnotation(tmp, reference, okDir, raw, defect);
            }
    }

    static void BoardAnnotation(string tmp, string reference, string okDir, byte[] bgr, HObject defect)
    {
        var shape = new { label = "component", description = "AN3-P0256", shape_type = "rectangle", points = new[] { new[] { 84, 72 }, new[] { 132, 104 } } };
        var board = new
        {
            format = "bmdianqiyuanjian-board-v1",
            view = "AN3",
            source_sha256 = Convert.ToHexString(SHA256.HashData(bgr)).ToLowerInvariant(),
            marks = new[] { new[] { 22, 25 }, new[] { 273, 39 }, new[] { 259, 184 }, new[] { 32, 174 } }
        };
        string annotation = Path.Combine(tmp, "摆正.an.json");
        // Dimensions and mapped point from the original board_frame implementation.
        File.WriteAllText(annotation, JsonSerializer.Serialize(new { imageWidth = 326, imageHeight = 239, an_board = board, shapes = new[] { shape } }));
        using var model = new GuangxunToolInfo { Profile = "AN3" };
        string output = Path.Combine(tmp, "带摆正.npz");
        var request = new GuangxunBuildRequest { ReferencePath = reference, OkDirectory = okDir, AnnotationPath = annotation, OutputPath = output };
        model.Build(Mode, request);
        model.PackagePath = output;
        var mark = model.Inspect(Mode, defect).Marks.Single();
        Check(mark.Label.StartsWith("AN3-P0256") && (mark.Points[0] - new Point(72, 65)).Length < 2,
            "导入原格式 .an.json，通过参考图 SHA 校验并将摆正后的已有编号映射回原图");
        request.OutputPath = Path.Combine(tmp, "误选参考图.npz");
        request.ReferencePath = Directory.GetFiles(okDir).Single();
        request.OkDirectory = tmp;
        ExpectFailure(() => model.Build(Mode, request), "标注与实际参考图 SHA 不一致时禁止重建");
    }

    static void Silver(string tmp, string package, byte[] raw, HObject image)
    {
        string sidecar = Path.ChangeExtension(package, ".silver.npz");
        var mask = new byte[Width * Height / 4];
        for (int y = 65; y < 90; y++)
            Array.Fill(mask, (byte)1, y * (Width / 2) + 76, 38);
        static byte[] Ints(params int[] values)
        {
            var bytes = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return bytes;
        }
        using (var output = ZipFile.Open(sidecar, ZipArchiveMode.Create))
        {
            NativeNumpy.WriteText(output, "template_sha256", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package))).ToLowerInvariant());
            NativeNumpy.Write(output, "version", "<i4", Array.Empty<int>(), Ints(1));
            NativeNumpy.Write(output, "board_shape", "<i4", new[] { 2 }, Ints(Height, Width));
            NativeNumpy.Write(output, "pcb_mask", "|u1", new[] { Height / 2, Width / 2 }, mask);
            NativeNumpy.Write(output, "pcb_envelope", "|u1", new[] { Height / 2, Width / 2 }, Enumerable.Repeat((byte)145, mask.Length).ToArray());
            var polys = Enumerable.Repeat(new[] { 20, 25, 31, 25, 31, 110, 20, 110 }, 5).SelectMany(p => p).ToArray();
            NativeNumpy.Write(output, "polygons", "<i4", new[] { 5, 4, 2 }, Ints(polys));
            NativeNumpy.Write(output, "limits", "<i4", new[] { 5 }, Ints(75, 260, 260, 260, 260));
            NativeNumpy.Write(output, "crop", "<i4", new[] { 4 }, Ints(0, 0, Width, Height));
            NativeNumpy.Write(output, "clean", "|u1", new[] { Height, Width, 3 }, raw);
        }
        using var model = new GuangxunToolInfo { Profile = "AN2", PackagePath = package };
        model.LoadModel(Mode);
        Check(model.Inspect(Mode, image).IsOk, "已校验银胶模板与 SHA，五条正常边缘及 PCB 均 OK");
        using var deposit = Paint(image, new[] { 160, 145, 205, 170 }, 250, 250, 250);
        Check(model.Inspect(Mode, deposit).Marks.Any(m => m.Label.Contains("PCB 银胶")), "银胶标定检出模拟 PCB 沉积物");
        using var ridge = Paint(image, new[] { 23, 25, 29, 110 }, 250, 250, 250);
        var ridges = model.Inspect(Mode, ridge).Marks;
        Check(ridges.Any(m => m.Label.StartsWith("E1 ") && m.Label.Contains("连续亮痕")), "银胶标定检出模拟 85 px 边缘亮痕");
        Check(ridges.Any(m => m.Label.StartsWith("E5 ") && m.Label.Contains("银胶候选")), "第五边带通过局部配准检出银胶面积异常");
        model.SilverArea = 80;
        ExpectFailure(() => model.Inspect(Mode, image), "银胶面积参数越界会中断检测");
        string invalid = Path.Combine(tmp, "配错模板.npz");
        File.Copy(package, invalid);
        File.Copy(sidecar, Path.ChangeExtension(invalid, ".silver.npz"));
        using (var output = ZipFile.Open(invalid, ZipArchiveMode.Update)) output.CreateEntry("different_binding");
        using var bad = new GuangxunToolInfo { Profile = "AN2", PackagePath = invalid };
        ExpectFailure(() => bad.LoadModel(Mode), "银胶 SHA 与模板不匹配会中断载入");
    }

    static void ExpectFailure(Action action, string label)
    {
        try { action(); }
        catch (InvalidDataException) { Console.WriteLine(label); return; }
        throw new Exception(label + " 未被拦截");
    }
}
