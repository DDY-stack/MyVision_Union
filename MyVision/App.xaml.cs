using HalconDotNet;
using MyVision.Models.Camera;
using MyVision.Models;
using MyVision.Models.Observers;
using MyVision.RegionConfigView;
using MyVision.RegionConfigViewModel;
using MyVision.ViewModels;
using MyVision.Views;
using MyVision.WorkDialogView;
using MyVision.WorkDialogViewModel;
using MyVision.WorkDialogViewModel.WorkDialogViewModel;
using Newtonsoft.Json;
using Prism.Ioc;
using Prism.Mvvm;
using Prism.Regions;
using System.Windows;
using WorkDialogView;

namespace MyVision
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App
    {
        static public JsonSerializerSettings options;
        protected override void OnExit(ExitEventArgs e)
        {
            LightService.Shutdown();
            base.OnExit(e);
        }
        protected override Window CreateShell()
        {
            if (!HslCommunication.Authorization.SetAuthorizationCode("b980977c-3323-4876-b633-c0bef93d75c1"))
            {
                MessageBox.Show("Hsl Err!");
            }
            var shell = Container.Resolve<MainWindow>();
            LightService.Startup();
            shell.Closed += (_, _) => LightService.Shutdown();
            return shell;
        }

        protected override void RegisterTypes(IContainerRegistry containerRegistry)
        {
            //注册视图
            containerRegistry.RegisterForNavigation<WorkView>();
            containerRegistry.RegisterForNavigation<ConfigView>();
            containerRegistry.RegisterForNavigation<LabelingView>();
            containerRegistry.RegisterForNavigation<HalconTestView>();
            containerRegistry.RegisterForNavigation<BackupView>();
            containerRegistry.RegisterForNavigation<ModbusTestView>();

            //注册运行模式导航
            containerRegistry.RegisterDialog<PersonalizationView,PersonalizationViewModel>();
            containerRegistry.RegisterForNavigation<GetImageModeView, GetImageModeViewModel>();
            containerRegistry.RegisterForNavigation<DeepLearningModeView,DeepLearningModeViewModel>();
            containerRegistry.RegisterForNavigation<YoloView, YoloViewModel>();
            containerRegistry.RegisterForNavigation<PatchCoreView, PatchCoreViewModel>();
            containerRegistry.RegisterForNavigation<EfficientADView, EfficientADViewModel>();
            containerRegistry.RegisterForNavigation<VitPoseView, VitPoseViewModel>();
            containerRegistry.RegisterForNavigation<HrnetView, HrnetViewModel>();
            containerRegistry.RegisterForNavigation<LabelInfoView, LabelInfoViewModel>();
            containerRegistry.RegisterForNavigation<FindModelModeView, FindModelModeViewModel>();
            containerRegistry.RegisterForNavigation<HDevProcedureModeView, HDevProcedureModeViewModel>();
            containerRegistry.RegisterForNavigation<ImageDiffModeView, ImageDiffModeViewModel>();
            containerRegistry.RegisterForNavigation<GrabEdgeModeView, GrabEdgeModeViewModel>();
            containerRegistry.RegisterForNavigation<MakeTemplateView, MakeTemplateViewModel>();

            //弹窗视图注册
            //workview弹窗
            containerRegistry.RegisterForNavigation<NewProjectView, NewProjectViewModel>();
            containerRegistry.RegisterForNavigation<ProcessingView, ProcessingViewModel>();
            containerRegistry.RegisterForNavigation<NewWindowView, NewWindowViewModel>();
            containerRegistry.RegisterDialog<LightConfigView, LightConfigViewModel>();
            containerRegistry.RegisterForNavigation<CalibrationView, CalibrationViewModel>();
            containerRegistry.RegisterForNavigation<RegionManagerView, RegionManagerViewModel>();
            containerRegistry.RegisterForNavigation<RegionConfigView.RegionConfigView, RegionConfigViewModel.RegionConfigViewModel>();
            containerRegistry.RegisterForNavigation<PredictImageView, PredictImageViewModel>();
            containerRegistry.RegisterForNavigation<PredictFolderView, PredictFolderViewModel>();
            containerRegistry.RegisterDialog<CameraView, CameraViewModel>();
            containerRegistry.RegisterDialog<AutoCalibrationView, AutoCalibrationViewModel>();
            containerRegistry.RegisterDialogWindow<DialogWindowBase2>("hide");

            //全局单例工具注册
            containerRegistry.RegisterSingleton<IImageObservable, ImageObservable>();
            containerRegistry.RegisterSingleton<ICameraObservable, CameraObservable>();
            containerRegistry.RegisterSingleton<CameraService>();
            containerRegistry.RegisterSingleton<FreeTcpPositioningService>();
            containerRegistry.Register<ICameraDevice, HikCameraDevice>("HikVision");
            containerRegistry.RegisterSingleton<ICameraManager, HikCameraManager>("HikVision");
            containerRegistry.Register<ICameraDevice, DahengCameraDevice>("Daheng");
            containerRegistry.RegisterSingleton<ICameraManager, DahengCameraManager>("Daheng");

        }
    }
}
