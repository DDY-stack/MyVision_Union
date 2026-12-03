using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using HalconDotNet;
using Models.Structures;
using MyLibrary0;
using MyVision.Models;
using MyVision.Models.Observers;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using MyVision.Views;
using MyVision.WorkDialogViewModel.WorkDialogViewModel;

internal static class Program
{
    [STAThread]
    static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                await Run(timeout.Token);
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        });
        return app.Run();
    }

    static async Task Run(CancellationToken token)
    {
        using var plcProbe = new TcpListener(IPAddress.Loopback, 0);
        plcProbe.Start();
        var legacyTrigger = JsonSerializer.SerializeToElement(new
        {
            IsModbusTrigger = true, IsIoTrigger = true, IsBnLocateMode = true,
            IsColorMachineLocateMode = true, IsFreeTcpTrigger = true,
            ModbusIp = "127.0.0.1", ModbusPort = ((IPEndPoint)plcProbe.LocalEndpoint).Port
        });
        var oldCamera = new { SerialNumber = "unused-camera", CameraType = "Daheng", RegisterCallback = true };
        var project = JsonSerializer.Deserialize<ProInfo>(JsonSerializer.Serialize(new
        {
            NeedOpenedCameraList = new[] { oldCamera },
            LocalizationCellInfos = new[] { new
            {
                CellName = "enabled", ProcessInfo = legacyTrigger, CameraInfo = oldCamera,
                LightInfo = new { IsLight = true, LightPort = "COM999", Brightness1 = 255 }
            } }
        }))!;
        var savedProject = JsonSerializer.SerializeToElement(project);
        var savedCell = savedProject.GetProperty("LocalizationCellInfos")[0];
        Require(!savedProject.TryGetProperty("NeedOpenedCameraList", out _) && !savedCell.TryGetProperty("CameraInfo", out _)
            && !savedCell.TryGetProperty("LightInfo", out _), "Saving an old project drops all device settings");
        project = savedProject.Deserialize<ProInfo>()!;
        var cell = project.LocalizationCellInfos.Single();
        Require(cell.CellName == "enabled", "Reopening the saved project preserves the inspection station");
        var persisted = JsonSerializer.SerializeToElement(cell.ProcessInfo);
        Require(cell.ProcessInfo.IsTcpTrigger && !legacyTrigger.EnumerateObject()
            .Any(field => persisted.TryGetProperty(field.Name, out _)), "Retired trigger settings are ignored");

        var region = new RegionInfo { ModeIndex = 2, ImageId = new() { "station", "pose-model" } };
        region.RegionRois.Add(new RoiInfo(false, HDrawingObject.HDrawingObjectType.RECTANGLE1,
            new List<double> { 0, 0, 159, 159 }, null));
        cell.HalconWindowInfo.Regions.Add(region);
        var disabled = new LocalizationCellInfo { CellName = "disabled", IsRun = false };
        disabled.HalconWindowInfo.Regions.Add(new RegionInfo { ModeIndex = 2, ImageId = new() { "disabled" } });
        var global = GlobalData.Instance;
        global.sysInfo = JsonSerializer.Deserialize<SysInfo>(
            """{"CameraType":"Daheng","IsTcpLongConnection":false,"ResultWaitTimeoutSeconds":1}""")!;
        var savedSystem = JsonSerializer.SerializeToElement(global.sysInfo);
        Require(!savedSystem.TryGetProperty("CameraType", out _) && global.sysInfo.ResultWaitTimeoutSeconds == 1,
            "Saving old system settings drops the camera brand and preserves the TCP timeout");
        project.LocalizationCellInfos.Add(disabled);
        global.proInfo = project;

        var folder = Directory.CreateTempSubdirectory("MyVision-TcpInspection-");
        global.ProjectSelected = folder.FullName;
        string positive = Path.Combine(folder.FullName, "part.bmp").Replace('\\', '/');
        string negative = Path.Combine(folder.FullName, "blank.bmp").Replace('\\', '/');
        var view = new MyHSmartWindowControlWPF { DataContext = cell };
        var window = new Window
        {
            Content = view, Width = 240, Height = 220, Left = -10000, Top = -10000,
            ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual
        };
        using var server = new TcpServerHelper(IPAddress.Loopback, ChooseLoopbackPort());
        var work = new WorkViewModel(null, null, new ImageObservable(), server);
        try
        {
            Require(server.IsRunning, "Private loopback listener started");
            window.Show();
            while (view.HalconWindow == null)
                await Task.Delay(30, token);
            cell.HalconWindowInfo.WindowControlWPF = view;
            CreatePartAndTemplate(region.TemplateMatchingInfo, positive, negative);
            var localFiles = LocalPredictHelper.GetImageFiles(folder.FullName);
            Require(localFiles.Select(Path.GetFileName).SequenceEqual(new[] { "blank.bmp", "part.bmp" }),
                "The local folder contains both inspection images");
            HImage localImage = null;
            try
            {
                Require(LocalPredictHelper.Run(cell, localFiles[1], ref localImage, "station"),
                    "Local inference loads and displays the file before online inspection starts");
                HOperatorSet.GetGrayval(cell.HalconWindowInfo.MyImage, 50, 55, out HTuple pixel);
                Require(pixel.I == 230 && !string.IsNullOrEmpty(cell.RunningDuration),
                    "The station inspected and displayed the selected part image");
                Console.WriteLine("PASS local image and folder inspection");
            }
            finally { localImage?.Dispose(); }

            async Task<JsonElement> Request(int style, string id, string path, string aiModel = "")
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, server.Port, token);
                return await Exchange(client, style, id, path, aiModel, token);
            }

            Expect(await Request(38, "station", positive), "err", "38 before start");
            work.StartRun();
            Expect(await Request(38, "station", positive), "0", "38 matching template");
            Expect(await Request(38, "station", negative), "1", "38 missing template");
            var retired = JsonSerializer.Deserialize<RegionInfo>(
                """{"ModeIndex":5,"IsRun":true,"ImageId":["station"]}""");
            cell.HalconWindowInfo.Regions.Add(retired);
            Expect(await Request(38, "station", positive), "1", "passing template with an enabled retired tool");
            region.IsRun = false;
            retired.IsRun = false;
            Expect(await Request(38, "station", positive), "1", "all regions for this image ID disabled");
            cell.HalconWindowInfo.Regions.Remove(retired);
            region.IsRun = true;
            Expect(await Request(38, "station", positive), "0", "restored template-only recipe");
            await CheckImageCapture(cell, folder.FullName, id => Request(38, id, positive),
                () => Request(38, "station", negative));
            using (var post = new TcpClient())
            {
                await post.ConnectAsync(IPAddress.Loopback, server.Port, token);
                await Send(post.GetStream(), 27, "station", positive, "", token);
                Expect(await Request(70, "station", ""), "0", "27 followed by 70");
                Expect(await Request(70, "station", ""), "err", "70 consumes result once");
            }
            var pose = await Request(100, "not-an-image-id", positive, "pose-model");
            Expect(pose, "0", "100 routes by ai_model");
            Require(pose.GetProperty("result").GetArrayLength() == 0, "100 returns a pose list for a template-only recipe");
            Expect(await Request(38, "disabled", positive), "err", "disabled station");
            cell.ProcessInfo.IsTcpTrigger = false;
            Expect(await Request(38, "station", positive), "err", "disabled TCP trigger");
            cell.ProcessInfo.IsTcpTrigger = true;
            cell.ProcessInfo.IsPosition = true; // No preprocessing procedure exists in this isolated recipe.
            Expect(await Request(38, "station", positive), "err", "inspection exception");
            cell.ProcessInfo.IsPosition = false;
            global.sysInfo.IsTcpLongConnection = true;
            using (var persistent = new TcpClient())
            {
                await persistent.ConnectAsync(IPAddress.Loopback, server.Port, token);
                Expect(await Exchange(persistent, 38, "station", positive, "", token), "0", "recovery after exception");
                Expect(await Exchange(persistent, 38, "station", negative, "", token), "1", "second reply on the same connection");
            }
            Require(!plcProbe.Pending(), "Legacy PLC settings generated no connection");
            work.StopRun();
            Expect(await Request(38, "station", positive), "err", "38 after stop");
            Console.WriteLine("PASS TCP inspection loopback");
        }
        finally
        {
            if (work.IsRunning) work.StopRun();
            window.Close();
            region.TemplateMatchingInfo.ClearModel();
            File.Delete(positive);
            File.Delete(negative);
            folder.Delete();
        }
    }

    static async Task CheckImageCapture(LocalizationCellInfo cell, string folder, Func<string, Task<JsonElement>> inspect,
        Func<Task<JsonElement>> inspectBlank)
    {
        string destination = Path.Combine(folder, "captures");
        var capture = new RegionInfo { ModeIndex = 0, ImageId = new() { "capture" }, SaveFilePath = destination };
        capture.RegionRois.Add(new RoiInfo(false, HDrawingObject.HDrawingObjectType.RECTANGLE1,
            new List<double> { 45, 50, 84, 79 }, null));
        capture.ReduceRois.Add(new RoiInfo(true, HDrawingObject.HDrawingObjectType.RECTANGLE1,
            new List<double> { 4, 4, 7, 7 }, null));
        cell.HalconWindowInfo.Regions.Add(capture);
        try
        {
            Expect(await inspect("station"), "0", "capture ignores other image IDs");
            Require(!Directory.Exists(destination), "No capture files for an unrelated ID");
            Expect(await inspect("capture"), "0", "capture-only recipe");
            string bmp = Directory.EnumerateFiles(destination, "capture_1.bmp", SearchOption.AllDirectories).Single();
            var idDirectory = new FileInfo(bmp).Directory!;
            Require(idDirectory.Name == "capture"
                && DateTime.TryParseExact(idDirectory.Parent!.Name, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out _),
                "Capture directory contains the date followed by the image ID");
            using (var saved = new HImage(bmp))
            {
                saved.GetImageSize(out int width, out int height);
                Require(width == 30 && height == 40 && saved.GetGrayval(0, 0).I == 0
                    && saved.GetGrayval(8, 8).I == 230 && saved.GetGrayval(5, 5).I == 114,
                    "Capture saves the cropped input with the configured mask filled");
            }
            capture.IsBMP = false;
            capture.IsPNG = true;
            Expect(await inspect("capture"), "0", "PNG capture");
            capture.IsPNG = false;
            capture.IsJPG = true;
            Expect(await inspect("capture"), "0", "JPEG capture");
            capture.IsJPG = false;
            capture.IsJPG100 = true;
            Expect(await inspect("capture"), "0", "JPEG 100 capture");
            Require(idDirectory.GetFiles().Select(f => f.Name).Order().SequenceEqual(
                new[] { "capture_1.bmp", "capture_2.png", "capture_3.jpg", "capture_4.jpg" }),
                "Capture numbering continues across file formats");
            capture.IsRun = false;
            Expect(await inspect("capture"), "1", "disabled image capture");
            Require(idDirectory.GetFiles().Length == 4, "Disabled capture does not write an image");
            capture.IsRun = true;
            capture.ImageId.Add("station");
            Expect(await inspectBlank(), "1", "successful capture with failing template");
            Require(Directory.EnumerateFiles(destination, "station_1.jpg", SearchOption.AllDirectories).Any(),
                "A failed template still allows capture for the same image ID");
        }
        finally
        {
            cell.HalconWindowInfo.Regions.Remove(capture);
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
        }
    }

    static int ChooseLoopbackPort()
    {
        using var reserve = new TcpListener(IPAddress.Loopback, 0);
        reserve.Start();
        return ((IPEndPoint)reserve.LocalEndpoint).Port;
    }

    static void CreatePartAndTemplate(TemplateMatchingInfo model, string positive, string negative)
    {
        using var blank = new HImage("byte", 160, 160);
        HOperatorSet.GenRectangle1(out HObject mark, 48, 52, 78, 69);
        using (mark)
        {
            HOperatorSet.PaintRegion(mark, blank, out HObject part, 230, "fill");
            using (part)
            {
                HOperatorSet.WriteImage(part, "bmp", 0, positive);
                HOperatorSet.WriteImage(blank, "bmp", 0, negative);
                HOperatorSet.GenRectangle1(out HObject area, 39, 43, 86, 80);
                using (area)
                {
                    model.ModelClass = ModelClass.ncc;
                    model.IsLocateMode = true;
                    model.AngleStart = 0;
                    model.AngleEnd = 0;
                    model.MinScore = 0.85;
                    Require(model.CreateModel(part, area, out string error), "Create test template: " + error);
                }
            }
        }
    }

    static async Task Send(NetworkStream stream, int style, string id, string path, string model, CancellationToken token)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new { style, id, path, code = "sample", ai_model = model });
        byte[] header = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(2), body.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
    }

    static async Task<JsonElement> Exchange(TcpClient client, int style, string id, string path, string model, CancellationToken token)
    {
        var stream = client.GetStream();
        await Send(stream, style, id, path, model, token);
        byte[] header = new byte[6];
        await stream.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(2));
        Require(BinaryPrimitives.ReadUInt16LittleEndian(header) == 1 && length is > 0 and < 65536, "Invalid response packet header");
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    static void Expect(JsonElement reply, string code, string label)
    {
        Require(reply.GetProperty("errCode").GetString() == code
            && reply.GetProperty("success").GetBoolean() == (code == "0"), $"{label}: {reply}");
        Console.WriteLine("PASS " + label);
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
