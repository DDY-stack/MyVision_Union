using Models.Structures;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using System.Reflection;
using System.Text.Json;

internal static class Program
{
    static int passed;

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Contains("--render-ui"))
        {
            var app = new MyVision.App();
            app.InitializeComponent();
        }
        CheckConfiguration();
        CheckRegionSelection();
        CheckInvalidConfiguration();
        TransportChecks.Run();
        if (args.Contains("--render-ui")) UiChecks.Render();
        Console.WriteLine($"PASS {passed} BN integration checks.");
    }

    static void CheckConfiguration()
    {
        var old = JsonSerializer.Deserialize<ProcessInfo>("{}");
        Require(!old.IsBnLocateMode && old.BnTriggerAddress == "500" && old.BnTriggerValue == 1
            && old.BnDoneAddress == "501" && old.BnDoneValue == 1, "old projects leave BN disabled and provide default addresses");
        var process = new ProcessInfo { IsColorMachineLocateMode = true, IsBnLocateMode = true,
            BnTriggerAddress = " 600 ", BnTriggerValue = 3, BnDoneAddress = " 601 ", BnDoneValue = 4 };
        Require(!process.IsModbusTrigger && !process.IsColorMachineLocateMode, "BN preserves trigger enablement and excludes color-machine mode");
        process.IsModbusTrigger = true;
        var restored = JsonSerializer.Deserialize<ProcessInfo>(JsonSerializer.Serialize(process));
        Require(restored.IsBnLocateMode && restored.IsModbusTrigger && !restored.IsColorMachineLocateMode
            && restored.BnTriggerAddress == "600" && restored.BnTriggerValue == 3
            && restored.BnDoneAddress == "601" && restored.BnDoneValue == 4, "BN process settings survive JSON roundtrip");
        process.IsModbusTrigger = false;
        restored = JsonSerializer.Deserialize<ProcessInfo>(JsonSerializer.Serialize(process));
        Require(restored.IsBnLocateMode && !restored.IsModbusTrigger,
            "loading a retained BN mode never re-enables a disabled Modbus trigger");
        process.IsFreeTcpTrigger = true;
        restored = JsonSerializer.Deserialize<ProcessInfo>(JsonSerializer.Serialize(process));
        Require(restored.IsFreeTcpTrigger && restored.IsBnLocateMode && !restored.IsModbusTrigger && !restored.IsTcpTrigger,
            "free TCP remains enabled when loading a retained BN mode");
        process.IsColorMachineLocateMode = true;
        Require(!process.IsBnLocateMode && process.IsColorMachineLocateMode, "color-machine mode excludes BN");
        var match = new TemplateMatchingInfo { BnResultAddress = " 602 ", BnOkValue = -10, BnNgValue = 20 };
        var restoredMatch = JsonSerializer.Deserialize<TemplateMatchingInfo>(JsonSerializer.Serialize(match));
        Require(restoredMatch.BnResultAddress == "602" && restoredMatch.BnOkValue == -10 && restoredMatch.BnNgValue == 20,
            "BN per-region settings survive JSON roundtrip");
        var oldMatch = JsonSerializer.Deserialize<TemplateMatchingInfo>("{}");
        Require(oldMatch.BnResultAddress == "" && oldMatch.BnOkValue == 1 && oldMatch.BnNgValue == 2,
            "old template configurations get separate BN result defaults");
        process.BnTriggerAddress = " "; process.BnDoneAddress = null; match.BnResultAddress = " ";
        Require(process.BnTriggerAddress == "" && process.BnDoneAddress == "" && match.BnResultAddress == "",
            "blank BN addresses remain blank for validation");
    }

    static LocalizationCellInfo ValidCell()
    {
        var cell = new LocalizationCellInfo();
        cell.ProcessInfo.IsModbusTrigger = true;
        cell.ProcessInfo.IsBnLocateMode = true;
        for (int i = 0; i < 4; i++)
        {
            var region = new RegionInfo { Name = $"区域 {i + 1}", ModeIndex = 2,
                ImageId = new List<string> { $"different-image-{i}" } };
            region.TemplateMatchingInfo.BnResultAddress = (510 + i).ToString();
            region.TemplateMatchingInfo.BnOkValue = 10 + i;
            region.TemplateMatchingInfo.BnNgValue = 20 + i;
            cell.HalconWindowInfo.Regions.Add(region);
        }
        return cell;
    }

    static List<BnRegionOutput> Build(LocalizationCellInfo cell)
    {
        var method = typeof(WorkViewModel).GetMethod("BuildBnRegionOutputs", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("BuildBnRegionOutputs was not found.");
        try { return (List<BnRegionOutput>)method.Invoke(null, new object[] { cell }); }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
    }

    static void CheckRegionSelection()
    {
        var cell = ValidCell();
        cell.HalconWindowInfo.Regions[0].TemplateMatchingInfo.IsLocateMode = true;
        cell.HalconWindowInfo.Regions[1].TemplateMatchingInfo.IsOffsetMode = true;
        cell.HalconWindowInfo.Regions[2].TemplateMatchingInfo.IsDefectMode = true;
        cell.HalconWindowInfo.Regions[3].ImageId.Clear();
        cell.HalconWindowInfo.Regions.Add(new RegionInfo { ModeIndex = 2, IsRun = false });
        cell.HalconWindowInfo.Regions.Add(new RegionInfo { ModeIndex = 1 });
        var outputs = Build(cell);
        Require(outputs.Count == 4 && outputs.Select(o => o.Key).SequenceEqual(cell.HalconWindowInfo.Regions.Take(4).Select(r => r.RegionKey)),
            "every enabled template region participates in order, regardless of mode or image IDs; disabled/non-template regions are excluded");
        Require(outputs.Select(o => o.Address).SequenceEqual(new[] { "510", "511", "512", "513" })
            && outputs.Select(o => (int)o.OkValue).SequenceEqual(new[] { 10, 11, 12, 13 })
            && outputs.Select(o => (int)o.NgValue).SequenceEqual(new[] { 20, 21, 22, 23 }), "per-region output snapshots preserve configured addresses and values");
        cell.HalconWindowInfo.Regions[0].TemplateMatchingInfo.BnOkValue = 99;
        Require(outputs[0].OkValue == 10, "captured cycle configuration remains stable after configuration changes");
    }

    static void CheckInvalidConfiguration()
    {
        Reject(c => c.ProcessInfo.ModbusIp = " ", "blank PLC IP");
        Reject(c => c.ProcessInfo.BnTriggerAddress = " ", "blank trigger address");
        Reject(c => c.ProcessInfo.BnDoneAddress = "", "blank completion address");
        Reject(c => c.HalconWindowInfo.Regions[0].TemplateMatchingInfo.BnResultAddress = "", "blank region result address");
        Reject(c => c.ProcessInfo.BnDoneAddress = "500", "duplicate trigger/completion addresses");
        Reject(c => c.HalconWindowInfo.Regions[0].TemplateMatchingInfo.BnResultAddress = " 500 ", "result address overlaps trigger after trimming");
        Reject(c => c.HalconWindowInfo.Regions[0].TemplateMatchingInfo.BnResultAddress = "501", "result address overlaps completion");
        Reject(c => c.HalconWindowInfo.Regions[1].TemplateMatchingInfo.BnResultAddress = "510", "duplicate region result addresses");
        Reject(c => c.ProcessInfo.BnTriggerValue = 0, "zero trigger value");
        Reject(c => c.ProcessInfo.BnDoneValue = 0, "zero completion value");
        Reject(c => c.ProcessInfo.BnTriggerValue = short.MaxValue + 1, "trigger exceeds Int16");
        Reject(c => c.ProcessInfo.BnDoneValue = short.MinValue - 1, "completion below Int16");
        Reject(c => c.HalconWindowInfo.Regions[0].TemplateMatchingInfo.BnOkValue = short.MaxValue + 1, "OK exceeds Int16");
        Reject(c => c.HalconWindowInfo.Regions[0].TemplateMatchingInfo.BnNgValue = short.MinValue - 1, "NG below Int16");
        Reject(c => { foreach (var r in c.HalconWindowInfo.Regions) r.IsRun = false; }, "no enabled template regions");
        Reject(c => c.HalconWindowInfo.Regions.Clear(), "empty workflow");
        Reject(c => c.HalconWindowInfo.Regions[0].RegionKey = "", "blank region identity");
        Reject(c => c.HalconWindowInfo.Regions[1].RegionKey = c.HalconWindowInfo.Regions[0].RegionKey, "duplicate region identities");
        var cell = ValidCell();
        cell.ProcessInfo.BnTriggerValue = short.MinValue; cell.ProcessInfo.BnDoneValue = short.MaxValue;
        cell.HalconWindowInfo.Regions[0].TemplateMatchingInfo.BnOkValue = 0;
        cell.HalconWindowInfo.Regions[0].TemplateMatchingInfo.BnNgValue = short.MinValue;
        Require(Build(cell).Count == 4, "Int16 boundary values and zero region results remain valid");
    }

    static void Reject(Action<LocalizationCellInfo> configure, string label)
    {
        var cell = ValidCell(); configure(cell);
        try { Build(cell); } catch (InvalidOperationException) { Require(true, "reject " + label); return; }
        throw new InvalidOperationException("Expected rejection: " + label);
    }

    static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("FAIL " + label);
        passed++; Console.WriteLine("PASS " + label);
    }
}
