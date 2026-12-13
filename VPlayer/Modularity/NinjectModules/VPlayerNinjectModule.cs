using System.Configuration;
using System.Data.Common;
using System.Reflection;
using Ninject;
using PCloudClient;
using VCore.Standard.Modularity.NinjectModules;
using VCore.Standard.Providers;
using VPlayer.Core.Modularity.Ninject;
using VPLayer.Domain;
using VPlayer.IPTV.Modularity;
using VPlayer.PCloud;
using VPlayer.Player.ViewModels;
using VPlayer.Providers;
using VPlayer.UPnP.Modularity;
using VPlayer.ViewModels;
using VPlayer.WindowsPlayer.Modularity.NinjectModule;
using VPlayer.WindowsPlayer.ViewModels;

namespace VPlayer.Modularity.NinjectModules
{
  public class VPlayerInfoProvider : IVPlayerInfoProvider
  {
    public string GetApplicationVersion()
    {
      var assemlby = Assembly.GetExecutingAssembly();

      return BasicInformationProvider.GetFormattedBuildVersion(assemlby);
    }
  }

  public class VPlayerNinjectModule : BaseNinjectModule
  {
    public override void Load()
    {
      base.Load();

      if (Kernel != null)
      {
        Kernel.Bind<IVPlayerInfoProvider>().To<VPlayerInfoProvider>();

        Kernel.Bind<IVPlayerCloudService>().To<VPlayerCloudService>()
          .InSingletonScope()
          .WithConstructorArgument(ConfigurationManager.AppSettings["PCloudPath"])
          .OnActivation(x => x.Initilize()); ;

        // Share one instance: separate services would each log in and each ask for pCloud's verification code.
        Kernel.Bind<IPCloudService>().ToMethod(context => context.Kernel.Get<IVPlayerCloudService>());

        using (VPLayer.Domain.Diagnostics.StartupMeasurements.Measure("Application / VPlayerCoreModule")) Kernel.Load<VPlayerCoreModule>();

        using (VPLayer.Domain.Diagnostics.StartupMeasurements.Measure("Application / IPTVModule")) Kernel.Load<IPTVModule>();
        using (VPLayer.Domain.Diagnostics.StartupMeasurements.Measure("Application / UPnPNinjectModule")) Kernel.Load<UPnPNinjectModule>();

        using (VPLayer.Domain.Diagnostics.StartupMeasurements.Measure("Application / WindowsPlayerNinjectModule")) Kernel.Load<WindowsPlayerNinjectModule>();

        Kernel.BindToSelfInSingletonScope<PlayerViewModel>();
        
      }
    }

    public override void RegisterViewModels()
    {
      base.RegisterViewModels();

      Kernel.Bind<MainWindowViewModel>().ToSelf().InSingletonScope();
     
    }
  }
}
