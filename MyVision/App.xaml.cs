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
        protected override Window CreateShell()
        {
            return Container.Resolve<MainWindow>();
        }

        protected override void RegisterTypes(IContainerRegistry containerRegistry)
        {
            //注册视图
            containerRegistry.RegisterForNavigation<WorkView>();
            containerRegistry.RegisterForNavigation<ConfigView>();
            containerRegistry.RegisterForNavigation<BackupView>();

            //注册运行模式导航
            containerRegistry.RegisterForNavigation<GetImageModeView, GetImageModeViewModel>();
            containerRegistry.RegisterForNavigation<DeepLearningModeView,DeepLearningModeViewModel>();
            containerRegistry.RegisterForNavigation<YoloView, YoloViewModel>();
            containerRegistry.RegisterForNavigation<PatchCoreView, PatchCoreViewModel>();
            containerRegistry.RegisterForNavigation<EfficientADView, EfficientADViewModel>();
            containerRegistry.RegisterForNavigation<LabelInfoView, LabelInfoViewModel>();
            containerRegistry.RegisterForNavigation<FindModelModeView, FindModelModeViewModel>();
            containerRegistry.RegisterForNavigation<GoldWireView, GoldWireViewModel>();
            containerRegistry.RegisterForNavigation<GuangxunToolView, GuangxunToolViewModel>();
            containerRegistry.RegisterForNavigation<MakeTemplateView, MakeTemplateViewModel>();

            //弹窗视图注册
            //workview弹窗
            containerRegistry.RegisterForNavigation<NewProjectView, NewProjectViewModel>();
            containerRegistry.RegisterForNavigation<NewWindowView, NewWindowViewModel>();
            containerRegistry.RegisterForNavigation<RegionConfigView.RegionConfigView, RegionConfigViewModel.RegionConfigViewModel>();
            containerRegistry.RegisterForNavigation<PredictImageView, PredictImageViewModel>();
            containerRegistry.RegisterForNavigation<PredictFolderView, PredictFolderViewModel>();

            //全局单例工具注册
            containerRegistry.RegisterSingleton<IImageObservable, ImageObservable>();
        }
    }
}
