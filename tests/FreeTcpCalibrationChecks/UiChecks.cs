using MyVision.Models;
using MyVision.Models.Camera;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using MyVision.Views;
using Prism.Services.Dialogs;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class UiChecks
{
    public static void Render()
    {
        Exception failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var global = GlobalData.Instance;
                var project = global.proInfo;
                var cell = new LocalizationCellInfo();
                var region = new RegionInfo();
                region.TemplateMatchingInfo.IsLocateMode = true;
                cell.HalconWindowInfo.Regions.Add(region);
                global.proInfo = new ProInfo();
                global.proInfo.LocalizationCellInfos.Add(cell);
                var cameras = new CameraService();
                cameras.CameraList.Add(new FakeCamera { Name = "123456789", DisplayName = "123456789|MER2-1220|Daheng" });
                using var service = new FreeTcpPositioningService(cameras);
                var vm = new AutoCalibrationViewModel(cameras, service);
                vm.OnDialogOpened(new DialogParameters { { "RegionInfo", region } });
                for (int i = 0; i < 9; i++) service.Samples.Add(new CalibrationPoint { Index = i + 1,
                    Row = 80 + i / 3 * 100, Column = 120 + i % 3 * 100, MachineX = 367.2456 + i, MachineY = 654.1235 + i });
                var view = new AutoCalibrationView { DataContext = vm };
                view.Measure(new Size(1100, 720));
                view.Arrange(new Rect(0, 0, 1100, 720));
                view.UpdateLayout();
                var bitmap = new RenderTargetBitmap(1100, 720, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                string output = Path.Combine(AppContext.BaseDirectory, "auto-calibration-ui.png");
                using (var file = File.Create(output))
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    encoder.Save(file);
                }
                Console.WriteLine("UI render: " + output);
                vm.OnDialogClosed();
                global.proInfo = project;
                app.Shutdown();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw failure;
    }
}
