using HalconDotNet;
using Models.Structures;
using MyLibrary0;
using MyVision.Models;
using MyVision.Models.Camera;
using MyVision.Models.Structures;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using RegionInfo = MyVision.Models.Structures.RegionInfo;

internal static class Program
{
    static int passed;
    static async Task Main(string[] args)
    {
        CheckParser();
        CheckFit();
        CheckAtomicSave();
        CheckImageMatching();
        TrajectoryOverlayChecks.Run(Require);
        await CheckTransport();
        await CheckService();
        if (args.Contains("--render-ui")) UiChecks.Render();
        Console.WriteLine($"PASS {passed} free TCP calibration checks.");
    }

    static void CheckParser()
    {
        Require(FreeTcpRequest.TryParse("C,367.2456,654.1235", out var calibration)
            && calibration.X == 367.2456 && calibration.Y == 654.1235, "parse documented calibration frame");
        Require(FreeTcpRequest.TryParse("R1", out var r1) && r1.Command == FreeTcpCommand.Angle
            && FreeTcpRequest.TryParse("R2", out var r2) && r2.Command == FreeTcpCommand.Position, "parse production commands");
        foreach (string line in new[] { "C,NaN,1", "C,Infinity,1", "C,1", "C,1,2,3", "R3", "", "R1,1", "C,1e9999,0" })
            Require(!FreeTcpRequest.TryParse(line, out _), "reject invalid frame " + line);
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Require(FreeTcpRequest.Number(367.2456) == "367.2456" && FreeTcpRequest.Number(-0.000001) == "0.0000",
                "wire format uses decimal points and avoids negative zero");
        }
        finally { CultureInfo.CurrentCulture = culture; }
        var old = JsonSerializer.Deserialize<ProcessInfo>("{}");
        Require(old.IsTcpTrigger && !old.IsFreeTcpTrigger && old.FreeTcpRegionKey == "", "old projects preserve original TCP behavior");
        var a = new RegionInfo(); var b = new RegionInfo();
        var oldPersonalization = JsonSerializer.Deserialize<MyVision.Models.Personalized.PersonalizedConfig>("{}");
        Require(!oldPersonalization.FreeTcpUseRelativeCompensation && !a.PersonalizedConfig.FreeTcpUseRelativeCompensation,
            "existing and newly created local projects preserve absolute robot coordinates by default");
        foreach (string json in new[] { """{"FreeTcpCompensationX":0}""", """{"FreeTcpInvertAngle":false}""" })
        {
            var imported = JsonSerializer.Deserialize<MyVision.Models.Personalized.PersonalizedConfig>(json);
            Require(imported.FreeTcpUseRelativeCompensation, "source projects retain relative corrections even with default field values");
        }
        foreach (string json in new[] {
            """{"FreeTcpUseRelativeCompensation":false,"FreeTcpStandardX":0}""",
            """{"FreeTcpStandardX":0,"FreeTcpUseRelativeCompensation":false}""" })
        {
            var restored = JsonSerializer.Deserialize<MyVision.Models.Personalized.PersonalizedConfig>(json);
            Require(!restored.FreeTcpUseRelativeCompensation, "explicit absolute mode survives either JSON field order");
        }
        Require(oldPersonalization.FreeTcpStandardX == 0 && oldPersonalization.FreeTcpStandardY == 0
            && oldPersonalization.FreeTcpCompensationX == 0 && oldPersonalization.FreeTcpCompensationY == 0
            && !oldPersonalization.FreeTcpInvertX && !oldPersonalization.FreeTcpInvertY && !oldPersonalization.FreeTcpInvertAngle,
            "old projects default standard position to zero");
        Require(a.RegionKey != b.RegionKey && JsonSerializer.Deserialize<RegionInfo>(JsonSerializer.Serialize(a)).RegionKey == a.RegionKey,
            "region identity persists independently of display numbering");
        old.IsModbusTrigger = true;
        old.IsFreeTcpTrigger = true;
        Require(!old.IsTcpTrigger && !old.IsModbusTrigger, "enabling free TCP separates it from local-image TCP and Modbus triggers");
    }

    static (double X, double Y) Map(double row, double col) => (0.12 * row + 0.23 * col + 120, -0.32 * row + 0.08 * col + 450);
    static CalibrationPoint[] Points() => Enumerable.Range(0, 9).Select(i => {
        double row = 30 + i / 3 * 80, col = 40 + i % 3 * 90;
        var xy = Map(row, col);
        return new CalibrationPoint { Index = i + 1, Row = row, Column = col, MachineX = xy.X, MachineY = xy.Y };
    }).ToArray();

    static void CheckFit()
    {
        var fit = MultiPointCalibrationInfo.Fit(Points(), 0.01);
        var expected = Map(79, 145);
        var actual = fit.Transform(79, 145);
        Require(Math.Abs(expected.X - actual.X) < 1e-8 && Math.Abs(expected.Y - actual.Y) < 1e-8 && fit.RmsError < 1e-8,
            "nine-point affine fit maps full-image row/column to robot X/Y");
        var collinear = Points();
        foreach (var p in collinear) p.Column = p.Row * 2;
        Throws(() => MultiPointCalibrationInfo.Fit(collinear, 1), "reject collinear points");
        var outlier = Points(); outlier[4].MachineX += 50;
        Throws(() => MultiPointCalibrationInfo.Fit(outlier, 0.1), "reject fit with excessive residual error");
        Throws(() => MultiPointCalibrationInfo.Fit(Points().Take(8).ToArray(), 1), "require exactly nine points");
        var restored = JsonSerializer.Deserialize<MultiPointCalibrationInfo>(JsonSerializer.Serialize(fit));
        Require(restored.HasMatrix && Math.Abs(restored.Transform(79, 145).X - expected.X) < 1e-8, "calibration matrix survives project JSON roundtrip");
    }

    static async Task CheckTransport()
    {
        var received = new List<string>();
        using var server = new LineTcpServer(IPAddress.Loopback, 0, async (_, line) => {
            received.Add(line);
            await Task.Delay(5);
            return line.StartsWith("C,") ? "OK" : line == "R1" ? "-2.1234" : "367.2456,654.1235";
        });
        server.Start();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
        await stream.WriteAsync(Encoding.ASCII.GetBytes("C,367."));
        await Task.Delay(20);
        Require(received.Count == 0, "fragmented command does not trigger before CRLF");
        await stream.WriteAsync(Encoding.ASCII.GetBytes("2456,654.1235\r"));
        await Task.Delay(20);
        Require(received.Count == 0, "CR alone does not terminate a command");
        await stream.WriteAsync(Encoding.ASCII.GetBytes("\nR1\r\nR2\r\n"));
        string[] replies = new[] { await ReadLine(reader), await ReadLine(reader), await ReadLine(reader) };
        Require(replies.SequenceEqual(new[] { "OK", "-2.1234", "367.2456,654.1235" })
            && received.SequenceEqual(new[] { "C,367.2456,654.1235", "R1", "R2" }), "split and coalesced frames produce ordered plain text replies");
        Require(client.Connected, "free protocol connection remains open between commands");
        using var rawClient = new TcpClient();
        await rawClient.ConnectAsync(IPAddress.Loopback, server.Port);
        using var raw = rawClient.GetStream();
        await raw.WriteAsync(Encoding.ASCII.GetBytes("R1\r\n"));
        byte[] bytes = new byte[9];
        await raw.ReadExactlyAsync(bytes).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Require(Encoding.ASCII.GetString(bytes) == "-2.1234\r\n", "responses include a signed correction, exact CRLF and no legacy binary header");
    }

    static void CheckImageMatching()
    {
        HOperatorSet.GenRectangle1(out HObject a, 80, 120, 98, 170);
        HOperatorSet.GenRectangle1(out HObject b, 80, 120, 140, 138);
        using (a) using (b)
        {
            HOperatorSet.Union2(a, b, out HObject product);
            using (product)
            {
                var cell = new LocalizationCellInfo();
                var region = new RegionInfo { ModeIndex = 2 };
                region.RegionRois.Add(new RoiInfo(false, HDrawingObject.HDrawingObjectType.RECTANGLE1,
                    new List<double> { 25, 35, 274, 364 }, null));
                var template = region.TemplateMatchingInfo;
                template.ModelClass = ModelClass.ncc; template.IsLocateMode = true;
                template.AngleStart = -5; template.AngleEnd = 5; template.NumLevels = 1; template.MinScore = 0.8;
                using var image = PaintProduct(product);
                using var crop = region.GetImagePart(image);
                HOperatorSet.GenRectangle1(out HObject modelRoi, 45, 75, 125, 145);
                using (modelRoi)
                    Require(template.CreateModel(crop, modelRoi, out string error), "create synthetic positioning template: " + error);
                var reference = template.Find(crop);
                var camera = new ImageCamera { Name = "SYNTHETIC", IsOpen = true, Image = image };
                var cameras = new CameraService(); cameras.CameraList.Add(camera);
                using var service = new ImageService(cameras);
                var config = new CameraInfo { SerialNumber = camera.Name };
                try
                {
                    var result = service.Capture(cell, region, config);
                    Require(result.IsFound && result.Hits.Count == 1
                        && Math.Abs(result.Row - reference.Row - 25) < 0.01
                        && Math.Abs(result.Column - reference.Column - 35) < 0.01,
                        "actual HALCON matching restores crop offsets to full-image coordinates");
                    HOperatorSet.MoveRegion(product, out HObject moved, 30, 50);
                    using (moved)
                    using (var movedImage = PaintProduct(moved))
                    {
                        camera.Image = movedImage;
                        var shifted = service.Capture(cell, region, config);
                        Require(shifted.IsFound && Math.Abs(shifted.Row - result.Row - 30) < 0.05
                            && Math.Abs(shifted.Column - result.Column - 50) < 0.05 && camera.FreshCount == 2,
                            "fresh camera captures locate translated products consistently");
                        Require(shifted.SourceWidth == 400 && shifted.SourceHeight == 300,
                            "capture records source image dimensions for calibration validation");
                    }
                    HOperatorSet.MoveRegion(product, out HObject second, 0, 160);
                    using (second)
                    {
                        HOperatorSet.Union2(product, second, out HObject both);
                        using (both)
                        using (var two = PaintProduct(both))
                        {
                            camera.Image = two;
                            var multiple = service.Capture(cell, region, config);
                            Require(multiple.Hits.Count == 2, "robot matching detects ambiguity even when normal NumMatches is one");
                            region.ReduceRois.Add(new RoiInfo(true, HDrawingObject.HDrawingObjectType.RECTANGLE1,
                                new List<double> { 45, 235, 125, 315 }, null));
                            var masked = service.Capture(cell, region, config);
                            Require(masked.Hits.Count == 1 && Math.Abs(masked.Column - result.Column) < 0.05,
                                "calibration and production apply the same mask in crop coordinates");
                        }
                    }
                }
                finally { template.ClearModel(); }
            }
        }
    }

    static void CheckAtomicSave()
    {
        string name = "atomic-calibration-check-" + Guid.NewGuid().ToString("N");
        string path = Path.Combine(AppContext.BaseDirectory, "Config", name + ".json");
        try
        {
            JsonConfig.SaveAtomic(new { Value = 123.5 }, name);
            string original = File.ReadAllText(path);
            Require(original.Contains("123.5"), "atomic configuration save writes a complete JSON file");
            File.SetAttributes(path, FileAttributes.ReadOnly);
            bool failed = false;
            try { JsonConfig.SaveAtomic(new { Value = 999.0 }, name); }
            catch (IOException) { failed = true; }
            catch (UnauthorizedAccessException) { failed = true; }
            Require(failed && File.ReadAllText(path) == original, "failed atomic replacement preserves the existing calibration file");
            Require(Directory.GetFiles(Path.GetDirectoryName(path), name + ".json.*.tmp").Length == 0,
                "failed save cleans up its own temporary file");
        }
        finally
        {
            if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); }
        }
    }

    static HObject PaintProduct(HObject product)
    {
        HOperatorSet.GenImageConst(out HObject background, "byte", 400, 300);
        using (background)
        {
            HOperatorSet.PaintRegion(product, background, out HObject image, 230, "fill");
            return image;
        }
    }

    static async Task<string> ReadLine(StreamReader reader) => await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3));

    static async Task CheckService()
    {
        var global = GlobalData.Instance;
        var original = global.proInfo;
        string originalProject = global.ProjectSelected, originalIp = global.sysInfo.FreeTcpListenIp;
        int originalPort = global.sysInfo.FreeTcpPort;
        string file = Path.Combine(Path.GetTempPath(), "calibration-" + Guid.NewGuid().ToString("N") + ".shm");
        File.WriteAllText(file, "test model timestamp");
        var cameras = new CameraService();
        var camera = new FakeCamera { Name = "CALIBRATION-CAMERA", IsOpen = true };
        cameras.CameraList.Add(camera);
        var cell = new LocalizationCellInfo { CellName = "Robot" };
        var region = new RegionInfo { Name = "Locator", ModeIndex = 2 };
        var template = region.TemplateMatchingInfo;
        template.ModelPath = file; template.IsLocateMode = true;
        template.AutoCalibration.Camera = new CameraInfo { SerialNumber = camera.Name, CameraType = "Daheng" };
        template.AutoCalibration.MaxError = 0.001;
        var originalCalibration = template.AutoCalibration;
        cell.HalconWindowInfo.Regions.Add(region);
        cell.ProcessInfo.IsFreeTcpTrigger = true;
        cell.ProcessInfo.FreeTcpRegionKey = region.RegionKey;
        Guid client = Guid.NewGuid(), other = Guid.NewGuid();
        using var service = new FakeService(cameras);
        try
        {
            global.proInfo = new ProInfo(); global.proInfo.LocalizationCellInfos.Add(cell);
            cell.CameraInfo.SerialNumber = "LEGACY-FLOW-CAMERA";
            Require(CameraService.CollectProjectCameraConfigs().Select(c => c.SerialNumber).SequenceEqual(new[] { camera.Name }),
                "free TCP opens the camera chosen in calibration instead of the legacy flow camera");
            global.ProjectSelected = "CalibrationChecks";
            global.sysInfo.FreeTcpListenIp = "127.0.0.1";
            var portFinder = new TcpListener(IPAddress.Loopback, 0);
            portFinder.Start(); global.sysInfo.FreeTcpPort = ((IPEndPoint)portFinder.LocalEndpoint).Port; portFinder.Stop();
            Require(await service.ProcessLineAsync(client, "C,1,2") == "NG", "calibration requests require an armed popup");
            Require(await service.ProcessLineAsync(client, "R1") == "NG", "production requests require running state");
            service.BeginCalibration(cell, region);
            Require(service.Trajectories.Last().Length == 0, "begin calibration clears the displayed trajectory");
            Require(await service.ProcessLineAsync(client, "C,bad,1") == "NG" && service.Samples.Count == 0, "invalid input does not consume a calibration point");
            foreach (var point in Points())
            {
                if (point.Index == 3)
                {
                    service.Next = new TemplateMatchResult();
                    Require(await service.ProcessLineAsync(client, "C,100,200") == "NG" && service.Samples.Count == 2,
                        "failed matching does not acknowledge or advance calibration");
                    Require(service.Trajectories.Last().Select(p => p.Index).SequenceEqual(new[] { 1, 2 }),
                        "failed matching keeps the two previously accepted trajectory points");
                    Require(await service.ProcessLineAsync(other, "C,100,200") == "NG", "another connection cannot interleave calibration points");
                }
                service.Next = Match(point.Row, point.Column);
                string command = "C," + point.MachineX.ToString("R", CultureInfo.InvariantCulture) + "," + point.MachineY.ToString("R", CultureInfo.InvariantCulture);
                if (point.Index == 9)
                {
                    service.FailSave = true;
                    Require(await service.ProcessLineAsync(client, command) == "NG" && ReferenceEquals(template.AutoCalibration, originalCalibration)
                        && service.Samples.Count == 8, "save failure keeps previous calibration and does not acknowledge the ninth point");
                    Require(service.Trajectories.Last().Select(p => p.Index).SequenceEqual(Enumerable.Range(1, 8)),
                        "failed ninth-point save keeps the accepted eight-point trajectory");
                    service.FailSave = false;
                }
                Require(await service.ProcessLineAsync(client, command) == "OK", "acknowledge successful calibration point " + point.Index);
                Require(service.Trajectories.Last().Select(p => p.Index).SequenceEqual(Enumerable.Range(1, point.Index))
                    && service.Trajectories.Last().Select(p => (p.Row, p.Column)).SequenceEqual(Points().Take(point.Index).Select(p => (p.Row, p.Column))),
                    "trajectory contains all accepted points in capture order at point " + point.Index);
                if (point.Index == 2)
                {
                    service.Next = Match(point.Row, point.Column);
                    Require(await service.ProcessLineAsync(client, command) == "NG" && service.Samples.Count == 2
                        && service.Trajectories.Last().Select(p => p.Index).SequenceEqual(new[] { 1, 2 }),
                        "duplicate capture does not append a trajectory point");
                }
            }
            Require(!service.IsCalibrating && service.Samples.Count == 9 && template.AutoCalibration.IsValidFor(template)
                && service.SaveCount == 1, "ninth accepted point fits, saves and completes calibration");
            Require(service.Trajectories.Last().Length == 9 && ReferenceEquals(service.TrajectoryCells.Last(), cell),
                "completed nine-point trajectory retains the target cell after calibration stops");
            Require(await service.ProcessLineAsync(client, "C,1,2") == "NG", "extra calibration commands cannot overwrite a completed fit");
            var persisted = JsonSerializer.Deserialize<TemplateMatchingInfo>(JsonSerializer.Serialize(template));
            Require(persisted.AutoCalibration.IsValidFor(persisted) && persisted.AutoCalibration.Points.Count == 9,
                "the complete calibration and selected camera reload from project JSON");
            service.StartProduction();
            service.Next = Match(100, 200);
            var standalone = Map(100, 200);
            Require(await service.ProcessLineAsync(client, "R2") == FreeTcpRequest.Number(standalone.X) + "," + FreeTcpRequest.Number(standalone.Y),
                "legacy R2 returns absolute machine coordinates");
            service.Next = Match(80, 90, 2.1234);
            Require(await service.ProcessLineAsync(client, "R1") == "2.1234", "legacy R1 keeps the original angle direction");
            region.PersonalizedConfig.FreeTcpUseRelativeCompensation = true;
            service.Next = Match(100, 200);
            Require(await service.ProcessLineAsync(client, "R2") == FreeTcpRequest.Number(-standalone.X) + "," + FreeTcpRequest.Number(-standalone.Y),
                "R2 independently captures fresh correction toward a zero standard, including after robot reconnection");
            int captures = service.Captures;
            service.Next = Match(80, 90, 2.1234);
            Require(await service.ProcessLineAsync(client, "R1") == "-2.1234", "R1 returns the correction toward the template angle in degrees");
            service.Next = Match(160, 210);
            var expected = Map(160, 210);
            Require(await service.ProcessLineAsync(other, "R2") == FreeTcpRequest.Number(-expected.X) + "," + FreeTcpRequest.Number(-expected.Y)
                && service.Captures == captures + 2, "R2 captures again after angle compensation and corrects the new position toward standard");
            service.Next = Match(180, 230);
            var repeated = Map(180, 230);
            Require(await service.ProcessLineAsync(client, "R2") == FreeTcpRequest.Number(-repeated.X) + "," + FreeTcpRequest.Number(-repeated.Y),
                "repeated R2 always captures again rather than replaying a previous result");
            region.PersonalizedConfig.FreeTcpStandardX = repeated.X + 5.25;
            region.PersonalizedConfig.FreeTcpStandardY = repeated.Y - 2.5;
            service.Next = Match(180, 230);
            Require(await service.ProcessLineAsync(client, "R2") == "5.2500,-2.5000",
                "R2 returns the motion from current mechanical position toward standard on both axes");
            foreach (var position in new[] { (Row: 180.0, Col: 230.0), (Row: 300.0, Col: 350.0) })
            {
                var current = Map(position.Row, position.Col);
                int capturesBeforeCorrection = service.Captures;
                service.Next = Match(position.Row, position.Col);
                string reply = await service.ProcessLineAsync(client, "R2");
                double[] delta = reply.Split(',').Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
                Require(delta.Length == 2
                    && Math.Abs(current.X + delta[0] - region.PersonalizedConfig.FreeTcpStandardX) < 0.00006
                    && Math.Abs(current.Y + delta[1] - region.PersonalizedConfig.FreeTcpStandardY) < 0.00006
                    && service.Captures == capturesBeforeCorrection + 1,
                    $"fresh R2 motion reaches standard from converted position ({position.Row},{position.Col}) without compensation or inversion");
            }
            service.Next = Match(80, 90, 2.1234);
            Require(await service.ProcessLineAsync(client, "R1") == "-2.1234", "standard XY does not change R1 angle correction");
            foreach (double currentDeviation in new[] { 12.5, -7.25, 0.0 })
            {
                int capturesBeforeAngle = service.Captures;
                service.Next = Match(80, 90, currentDeviation);
                double correction = double.Parse(await service.ProcessLineAsync(client, "R1"), CultureInfo.InvariantCulture);
                Require(Math.Abs(currentDeviation + correction) < 0.00006
                    && service.Captures == capturesBeforeAngle + 1,
                    $"fresh R1 rotation returns current angular deviation {currentDeviation} to template reference zero");
            }
            var normalizeOffset = typeof(TemplateMatchingInfo).GetMethod("NormalizeOffsetAngle", BindingFlags.Instance | BindingFlags.NonPublic)!;
            foreach (var pose in new[] { (Current: 179.0, Reference: -179.0), (Current: -179.0, Reference: 179.0),
                (Current: -180.0, Reference: 180.0) })
            {
                double currentDeviation = (double)normalizeOffset.Invoke(template, new object[] { pose.Current - pose.Reference })!;
                service.Next = Match(80, 90, currentDeviation);
                double correction = double.Parse(await service.ProcessLineAsync(client, "R1"), CultureInfo.InvariantCulture);
                double turnsFromReference = (pose.Current + correction - pose.Reference) / 360;
                Require(Math.Abs(correction) <= 2
                    && Math.Abs(turnsFromReference - Math.Round(turnsFromReference)) < 1e-8,
                    $"R1 corrects wrapped angle {pose.Current} toward {pose.Reference} using the normalized template deviation");
            }
            template.AutoCalibration.AngleCoefficient = -1;
            service.Next = Match(80, 90, 12.5);
            Require(await service.ProcessLineAsync(client, "R1") == "12.5000",
                "manual negative angle coefficient reverses the default correction direction");
            template.AutoCalibration.AngleCoefficient = 1;
            var restoredRegion = JsonSerializer.Deserialize<RegionInfo>(JsonSerializer.Serialize(region));
            Require(restoredRegion.PersonalizedConfig.FreeTcpStandardX == region.PersonalizedConfig.FreeTcpStandardX
                && restoredRegion.PersonalizedConfig.FreeTcpStandardY == region.PersonalizedConfig.FreeTcpStandardY,
                "per-region standard XY survives project JSON roundtrip");
            region.PersonalizedConfig.FreeTcpCompensationX = 1.25;
            region.PersonalizedConfig.FreeTcpCompensationY = -0.5;
            template.AutoCalibration.AngleCoefficient = 2;
            template.AutoCalibration.AngleOffset = 3;
            for (int mask = 0; mask < 8; mask++)
            {
                var settings = region.PersonalizedConfig;
                settings.FreeTcpInvertX = (mask & 1) != 0;
                settings.FreeTcpInvertY = (mask & 2) != 0;
                settings.FreeTcpInvertAngle = (mask & 4) != 0;
                service.Next = Match(180, 230);
                string xy = FreeTcpRequest.Number(settings.FreeTcpInvertX ? -6.5 : 6.5) + ","
                    + FreeTcpRequest.Number(settings.FreeTcpInvertY ? 3 : -3);
                Require(await service.ProcessLineAsync(client, "R2") == xy, "XY compensation applies before independent output inversion combination " + mask);
                service.Next = Match(80, 90, 2.1234);
                Require(await service.ProcessLineAsync(client, "R1") == (settings.FreeTcpInvertAngle ? "1.2468" : "-1.2468"),
                    "angle inversion applies after correction coefficient and offset combination " + mask);
            }
            restoredRegion = JsonSerializer.Deserialize<RegionInfo>(JsonSerializer.Serialize(region));
            Require(restoredRegion.PersonalizedConfig.FreeTcpInvertX && restoredRegion.PersonalizedConfig.FreeTcpInvertY
                && restoredRegion.PersonalizedConfig.FreeTcpInvertAngle
                && restoredRegion.PersonalizedConfig.FreeTcpCompensationX == 1.25 && restoredRegion.PersonalizedConfig.FreeTcpCompensationY == -0.5
                && restoredRegion.TemplateMatchingInfo.AutoCalibration.AngleOffset == 3,
                "output inversion and XYZ compensation survive project JSON roundtrip");
            region.PersonalizedConfig.FreeTcpInvertX = region.PersonalizedConfig.FreeTcpInvertY = region.PersonalizedConfig.FreeTcpInvertAngle = false;
            region.PersonalizedConfig.FreeTcpCompensationX = region.PersonalizedConfig.FreeTcpCompensationY = 0;
            template.AutoCalibration.AngleCoefficient = 1;
            template.AutoCalibration.AngleOffset = 0;
            region.PersonalizedConfig.FreeTcpStandardX = repeated.X;
            region.PersonalizedConfig.FreeTcpStandardY = repeated.Y;
            service.Next = Match(180, 230);
            Require(await service.ProcessLineAsync(client, "R2") == "0.0000,0.0000", "standard position returns zero displacement");
            region.PersonalizedConfig.FreeTcpStandardX = double.NaN;
            service.Next = Match(180, 230);
            Require(await service.ProcessLineAsync(client, "R2") == "NG", "nonfinite standard cannot produce invalid robot coordinates");
            region.PersonalizedConfig.FreeTcpStandardX = region.PersonalizedConfig.FreeTcpStandardY = 0;
            service.Next = Match(180, 230); service.Next.SourceWidth = 320;
            Require(await service.ProcessLineAsync(client, "R2") == "NG", "changed image resolution cannot return stale calibrated coordinates");
            service.StopProduction();
            Require(await service.ProcessLineAsync(client, "R1") == "NG", "stop running blocks robot production triggers");
            string sn = template.AutoCalibration.Camera.SerialNumber;
            template.AutoCalibration.Camera.SerialNumber = "OTHER";
            Require(!template.AutoCalibration.IsValidFor(template), "camera change invalidates saved calibration");
            template.AutoCalibration.Camera.SerialNumber = sn;
            File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddSeconds(10));
            Require(template.AutoCalibration.IsValidFor(template), "template timestamp change preserves camera calibration");
            string previousModelPath=template.ModelPath;
            var previousChannel=template.MatchChannel;
            template.ModelPath="different-template.shm";
            template.MatchChannel=(MatchChannel)(((int)previousChannel + 1) % 4);
            Require(template.AutoCalibration.IsValidFor(template), "template path and channel change preserve camera calibration");
            template.ModelPath=previousModelPath;
            template.MatchChannel=previousChannel;
            service.StartProduction();
            service.Next=Match(180,230);
            Require(await service.ProcessLineAsync(client,"R2") != "NG", "production reuses calibration after template update");
            service.StopProduction();
            service.BeginCalibration(cell, region);
            Require(service.Samples.Count == 0 && service.Trajectories.Last().Length == 0,
                "starting a new calibration resets the previous nine-point trajectory");
            service.StopCalibration();
        }
        finally
        {
            service.Dispose();
            global.proInfo = original; global.ProjectSelected = originalProject;
            global.sysInfo.FreeTcpListenIp = originalIp; global.sysInfo.FreeTcpPort = originalPort;
            File.Delete(file);
        }
    }

    internal static TemplateMatchResult Match(double row, double col, double angle = 0) => new()
    {
        IsFound = true, IsOk = true, Row = row, Column = col, OffsetAngleDeg = angle,
        SourceWidth = 640, SourceHeight = 480,
        Hits = new List<TemplateMatchHit> { new() { Row = row, Column = col } }
    };
    static void Throws(Action action, string name)
    {
        try { action(); } catch (InvalidOperationException) { Require(true, name); return; }
        throw new Exception("FAIL " + name);
    }
    static void Require(bool value, string name)
    {
        if (!value) throw new Exception("FAIL " + name);
        passed++; Console.WriteLine("PASS " + name);
    }
}

sealed class FakeService(CameraService cameras) : FreeTcpPositioningService(cameras)
{
    public TemplateMatchResult Next;
    public int Captures, SaveCount;
    public bool FailSave;
    public List<CalibrationPoint[]> Trajectories { get; } = new();
    public List<LocalizationCellInfo> TrajectoryCells { get; } = new();
    protected override void DisplayCalibrationTrajectory(LocalizationCellInfo cell)
    {
        Trajectories.Add(Samples.Select(p => new CalibrationPoint
            { Index = p.Index, Row = p.Row, Column = p.Column }).ToArray());
        TrajectoryCells.Add(cell);
    }
    protected override TemplateMatchResult CaptureMatch(LocalizationCellInfo cell, RegionInfo region, CameraInfo config)
    { Captures++; return Next; }
    protected override void SaveProject()
    { if (FailSave) throw new IOException("simulated save failure"); SaveCount++; }
}

class FakeCamera : ICameraDevice
{
    public string Name { get; set; }
    public string DisplayName { get; set; }
    public bool IsSnap { get; set; }
    public bool IsOpen { get; set; }
    public bool Continuous { get; set; }
    public CameraInfo Config { get; set; } = new();
    public void Connect(string sn) => IsOpen = true;
    public void Start() => IsSnap = true;
    public void Stop() => IsSnap = false;
    public void Snap() { }
    public HObject GetHImage(uint timeout) => null;
    public void ChangeMode(bool continuous) => Continuous = continuous;
    public void Close() { IsOpen = false; IsSnap = false; }
    public void SetParameter(CameraParameter parameter) { }
    public void SetTriggerMode(int mode) { }
}

sealed class ImageCamera : FakeCamera, ICameraDevice
{
    public HObject Image;
    public int FreshCount;
    public HObject GrabFresh(uint timeout)
    {
        FreshCount++;
        HOperatorSet.CopyImage(Image, out HObject copy);
        return copy;
    }
}

sealed class ImageService(CameraService cameras) : FreeTcpPositioningService(cameras)
{
    public TemplateMatchResult Capture(LocalizationCellInfo cell, RegionInfo region, CameraInfo config)
        => base.CaptureMatch(cell, region, config);
}
