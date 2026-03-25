using MyVision.ProcessUI.ProcessViewModels;
using MyVision.ProcessUI.ProcessViews;
using MyVision.Views;
using Prism.Ioc;
using Prism.Mvvm;
using System.Windows;

namespace MyVision
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App
    {
        protected override Window CreateShell()
        {
            return Container.Resolve<MainWindow>();
        }

        protected override void RegisterTypes(IContainerRegistry containerRegistry)
        {
            //注册视图
            containerRegistry.RegisterForNavigation<WorkView>();

            ViewModelLocationProvider.Register<PreProcessingView, PreProcessingViewModel>();
        }
    }
}
