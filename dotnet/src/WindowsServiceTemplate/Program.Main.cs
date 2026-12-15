using System;

namespace TemplateNamespace {

  // Program.Main.cs
  // The application specific half (CreateWorkers / OnRegisterConsoleCommands) lives in 'Program.cs'.

  /// <summary>
  /// Entry point which supports the following modes:
  /// started by the SCM: runs the workers as Windows service;
  /// '--install-service' / '--uninstall-service' / '--service-status': service administration;
  /// 'Run': runs the workers in foreground (also on Linux/containers);
  /// any other args: one-shot command invocation;
  /// no args: interactive console.
  /// </summary>
  public static partial class Program {

    static partial void OnRegisterConsoleCommands(ConsoleAdapter consoleAdapter);

    /// <summary>
    /// Main entry point.
    /// </summary>
    public static int Main(string[] args) {

      if (WindowsServiceAdapter.IsRunningAsWindowsService()) {
        WindowsServiceAdapter.RunAsWindowsService(CreateWorkers());
        return 0;
      }

      if (WindowsServiceAdapter.TryHandleServiceCommandlineArgs(args, out int serviceExitCode)) {
        return serviceExitCode;
      }

      ConsoleAdapter consoleAdapter = new ConsoleAdapter();
      OnRegisterConsoleCommands(consoleAdapter);
      consoleAdapter.RegisterInvokationTarget(new WindowsServiceCommands());

      if (args.Length > 0) {
        return consoleAdapter.InvokeCommand(args);
      }

      WindowsServiceAdapter.PrintInstallationHints();

      consoleAdapter.EnterConsoleLoop();

      return 0;
    }

  }

}
