using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Hosting;

namespace TemplateNamespace {

  // Program.Main.cs = stable hosting half (basic IOC order only, generic logic lives in the T4 adapters).
  // The application specific half (OnConfigureServices / OnRunApplication) lives in 'Program.Configure.cs'.

  public static partial class Program {

    static partial void OnConfigureServices(
      IServiceCollection services,
      IConfiguration config
    );

    static partial void OnRunApplication(
      WebApplication app,
      IConfiguration config,
      IServiceProvider services,
      IWebHostEnvironment environment,
      IHostApplicationLifetime lifetime
    );

    /// <summary>
    /// Entry point - the same EXE runs by double-click / Visual Studio, in IIS and as Windows service.
    /// Service administration: 'InstallService [name] [displayName] LaunchProfile=SelfHost --start',
    /// 'UninstallService [name] [--remove-ca]', 'StartService [name]', 'StopService [name]', 'ServiceStatus [name]',
    /// 'OpenFirewall', 'CloseFirewall' (each with optional '--elevate'; without name the service registered
    /// for this EXE is resolved automatically).
    /// </summary>
    public static int Main(string[] args) {

      if (WindowsServiceAspNetCoreAdapter.TryHandleServiceCommandlineArgs(args, out int serviceExitCode)) {
        return serviceExitCode;
      }

      WebApplicationBuilder builder = WindowsServiceAspNetCoreAdapter.CreateBuilder(args);

      IConfiguration config = builder.Configuration;

      OnConfigureServices(builder.Services, config);

      WebApplication app = builder.Build();

      //setting 'ProdMode' (missing = derived from the environment name, see 'IsProdMode')
      app.UseDeveloperExceptionPageUnlessProdMode(config);

      WindowsServiceAspNetCoreAdapter.UseSelfHostingMiddlewares(app);

      app.UseDefaultFiles();

      OnRunApplication(app, config, app.Services, app.Environment, app.Lifetime);

      app.Run();

      return 0;
    }

  }

}
