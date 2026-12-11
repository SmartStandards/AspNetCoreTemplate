using System;
using System.Threading;

namespace TemplateNamespace {

  /// <summary>
  /// Demo commands which are available in the interactive console and via commandline.
  /// </summary>
  public class DemoCommands {

    /// <summary>
    /// Adds two numbers.
    /// </summary>
    /// <param name="a">first summand</param>
    /// <param name="b">second summand</param>
    public int Add(int a, int b) {
      return a + b;
    }

    /// <summary>
    /// Greets someone.
    /// </summary>
    /// <param name="name">the name to greet</param>
    /// <param name="loud">use upper case</param>
    public string Greet(string name, bool loud = false) {

      string greeting = "Hello " + name + "!";

      if (loud) {
        return greeting.ToUpperInvariant();
      }

      return greeting;
    }

    /// <summary>
    /// Runs the demo worker in foreground until Ctrl+C is pressed (same behavior as the service).
    /// </summary>
    public bool Run() {

      int exitCode = WindowsServiceAdapter.RunInForeground(Program.CreateWorkers());
      return (exitCode == 0);
    }

  }

  /// <summary>
  /// Entry point which supports the following modes:
  /// started by the SCM: runs the workers as Windows service;
  /// '--install-service' / '--uninstall-service' / '--service-status': service administration;
  /// 'Run': runs the workers in foreground (also on Linux/containers);
  /// any other args: one-shot command invocation;
  /// no args: interactive console.
  /// </summary>
  public static class Program {

    /// <summary>
    /// Creates the workers which are executed in service and foreground mode.
    /// </summary>
    public static Action<CancellationToken>[] CreateWorkers() {

      DemoWorker demoWorker = new DemoWorker(TimeSpan.FromSeconds(5));
      return new Action<CancellationToken>[] { demoWorker.Run };
    }

    /// <summary>
    /// Main entry point.
    /// </summary>
    public static int Main(string[] args) {

      if (WindowsServiceAdapter.IsRunningAsWindowsService()) {
        WindowsServiceAdapter.RunAsWindowsService(CreateWorkers());
        return 0;
      }

      int serviceExitCode;

      if (WindowsServiceAdapter.TryHandleServiceCommandlineArgs(args, out serviceExitCode)) {
        return serviceExitCode;
      }

      ConsoleAdapter consoleAdapter = new ConsoleAdapter();
      consoleAdapter.Title = "TemplateWindowsService (interactive mode)";
      consoleAdapter.RegisterInvokationTarget(new DemoCommands());
      consoleAdapter.RegisterInvokationTarget(new WindowsServiceCommands());

      if (args.Length > 0) {
        return consoleAdapter.InvokeCommand(args);
      }

      consoleAdapter.EnterConsoleLoop();
      return 0;
    }

  }

}
