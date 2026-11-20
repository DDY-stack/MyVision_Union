using System.Reflection;
using System.Text.Json;
using MyVision.Models;
using MyVision.Models.Structures;

Exception failure = null;
var checks = new Thread(() =>
{
    try
    {
static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
static void PumpSend()
{
    var frame = new System.Windows.Threading.DispatcherFrame();
    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
    timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
    timer.Start(); System.Windows.Threading.Dispatcher.PushFrame(frame);
}
var light = new LightInfo { IsLight = true, LightPort = "COM_TEST", Brightness1 = 100, Brightness2 = 50, Brightness3 = 0, Brightness4 = 255, SettleMilliseconds = 0 };
Require(light.BuildCommand(true).SequenceEqual(new byte[] { 0x42,100,50,0,255,0x45,0x2a }), "4-channel packet");
light.TypeIndex = 1;
var packet = light.BuildCommand(true);
Require(packet.Length == 43 && packet.Take(5).SequenceEqual(new byte[] {0x53,100,50,0,255}) && packet.Skip(5).Take(36).All(b => b == 0) && packet[^2] == 0x43 && packet[^1] == 0x23, "40-channel packet");
Require(light.BuildCommand(false).Skip(1).Take(40).All(b => b == 0), "all channels off");
light.ModeIndex = 1;
var restored = JsonSerializer.Deserialize<LightInfo>(JsonSerializer.Serialize(light));
Require(restored.ModeIndex == 1 && restored.Brightness4 == 255 && restored.IsLight, "settings round trip");
var events = new List<string>();
var sent = new List<LightInfo>();
typeof(LightService).GetField("write", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null,
    (Action<LightInfo,bool>)((settings,on) => { events.Add(on ? "on" : "off"); sent.Add(settings.Copy()); }));
int result = LightService.Capture(light, () => { events.Add("capture"); return 7; });
Require(result == 7 && events.SequenceEqual(new[] { "on", "capture", "off" }), "capture sequence");
events.Clear();
try { LightService.Capture<int>(light, () => throw new InvalidOperationException("timeout")); }
catch (InvalidOperationException) { }
Require(events.SequenceEqual(new[] {"on", "off"}), "capture failure turns light off");
events.Clear();
light.ModeIndex = 0;
LightService.Capture(light, () => { events.Add("capture"); return true; });
Require(events.SequenceEqual(new[] {"on", "capture"}), "constant mode remains lit");
events.Clear();
light.IsLight = false;
LightService.Capture(light, () => { events.Add("capture"); return true; });
Require(events.SequenceEqual(new[] {"capture"}), "disabled bypasses serial");
events.Clear();
light.IsLight = true;
var project = new ProInfo();
project.LocalizationCellInfos.Add(new LocalizationCellInfo { LightInfo = light.Copy() });
Require(LightService.ApplyProject(project), "project initialization succeeds");
Require(events.SequenceEqual(new[] {"off", "on"}), "project change closes old light and restores constant mode");
events.Clear();
LightService.Startup();
Require(events.SequenceEqual(new[] {"off", "on"}), "software startup restores saved constant mode");
events.Clear();
project.LocalizationCellInfos[0].LightInfo.ModeIndex = 1;
Require(LightService.ApplyProject(project), "pulse project initialization succeeds");
Require(events.SequenceEqual(new[] {"off", "off"}), "pulse mode initially off");
events.Clear();
GlobalData.Instance.proInfo = project;
var cell = project.LocalizationCellInfos[0];
cell.LightInfo.IsLight = false;
var vm = new MyVision.WorkDialogViewModel.LightConfigViewModel();
var parameters = new Prism.Services.Dialogs.DialogParameters();
parameters.Add("LocalizationCellInfo", cell);
vm.OnDialogOpened(parameters);
vm.LightInfo.ModeIndex = 0;
events.Clear(); sent.Clear();
vm.LightInfo.Brightness1 = 139;
PumpSend();
Require(cell.LightInfo.IsLight && events.SequenceEqual(new[] { "on" }) && sent[^1].Brightness1 == 139,
    "changing brightness automatically enables and sends the current value");
events.Clear(); sent.Clear();
for (int i = 140; i <= 150; i++) vm.LightInfo.Brightness1 = i;
PumpSend();
vm.LightInfo.Brightness1 = 151; PumpSend();
Require(events.SequenceEqual(new[] { "on", "on" }) && sent[0].Brightness1 == 150 && sent[1].Brightness1 == 151,
    "dragging sends intermediate updates without turning lights off or waiting for drag completion");
vm.LightInfo.Brightness4 = 77;
GlobalData.Instance.ProjectSelected = "LightControlChecks";
vm.OnDialogClosed();
Require(cell.LightInfo.Brightness1 == 151 && cell.LightInfo.Brightness4 == 77,
    "closing flushes the final unsent edit");
var savedProject = MyLibrary0.JsonConfig.Read<ProInfo>("LightControlChecks/ProInfo");
Require(savedProject.LocalizationCellInfos[0].LightInfo.Brightness4 == 77,
    "closing saves current settings to project JSON");
events.Clear();
vm.LightInfo.Brightness1 = 152; PumpSend();
Require(events.Count == 0, "closed dialog stops sending");
vm.OnDialogOpened(parameters);
vm.LightInfo.ModeIndex = 1; PumpSend();
events.Clear();
vm.OnDialogClosed();
Require(events.SequenceEqual(new[] { "off" }) && cell.LightInfo.ModeIndex == 1,
    "closing pulse mode ends adjustment preview and leaves light off");
var startup = MyLibrary0.JsonConfig.Read<List<LightInfo>>("LightStartup");
Require(startup.Count == 1 && startup[0].ModeIndex == 1 && startup[0].Brightness4 == 77,
    "closing saves the latest startup settings");
events.Clear();
LightService.Shutdown();
Require(events.SequenceEqual(new[] {"off"}), "shutdown turns light off");
Console.WriteLine("Light control checks passed.");

if (args.Contains("--render"))
{
    var thread = new Thread(() =>
    {
        var app = new System.Windows.Application();
        app.Resources.MergedDictionaries.Add(new MaterialDesignThemes.Wpf.BundledTheme { BaseTheme = MaterialDesignThemes.Wpf.BaseTheme.Light, PrimaryColor = MaterialDesignColors.PrimaryColor.BlueGrey, SecondaryColor = MaterialDesignColors.SecondaryColor.Blue });
        foreach (string uri in new[] { "pack://application:,,,/HandyControl;component/Themes/SkinDefault.xaml", "pack://application:,,,/MaterialDesignThemes.Wpf;component/Themes/MaterialDesign3.Defaults.xaml", "pack://application:,,,/HandyControl;component/Themes/Theme.xaml" })
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri(uri) });
        var view = new MyVision.WorkDialogView.LightConfigView { DataContext = new MyVision.WorkDialogViewModel.LightConfigViewModel() };
        var size = new System.Windows.Size(780, 530);
        view.Measure(size); view.Arrange(new System.Windows.Rect(size)); view.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(780,530,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = System.IO.File.Create("tests/LightControlChecks/light-preview.png"); encoder.Save(file);
    });
    thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
}


    }
    catch (Exception ex) { failure = ex; }
});
checks.SetApartmentState(ApartmentState.STA);
checks.Start(); checks.Join();
if (failure != null) throw failure;
