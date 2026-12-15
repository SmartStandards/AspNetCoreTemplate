using System;
using UJMW.CommandLineFacade;

namespace TemplateNamespace {

  // Program.Main.cs
  // The application specific half (CreateWorkers / OnRegisterConsoleCommands / OnRegisterUjmwServices) lives in 'Program.cs'.

  /// <summary>
  /// Entry point which supports the following modes:
  /// started by the SCM: runs the workers as Windows service;
  /// 'InstallService' / 'UninstallService' / 'StartService' / 'StopService' / 'ServiceStatus': service administration;
  /// 'Run': runs the workers in foreground (also on Linux/containers);
  /// 'UJMW?' as first arg or env 'UJMW_STDIO=1': UJMW invocation via 'UJMW.CommandLineFacade';
  /// any other args: one-shot command invocation;
  /// no args: interactive console (redirected stdin: scripted console, a first line 'UJMW? ...' switches to UJMW over stdio).
  /// </summary>
  public static partial class Program {

    private const string _UjmwKeyword = "UJMW?";

    static partial void OnRegisterConsoleCommands(ConsoleAdapter consoleAdapter);

    static partial void OnRegisterUjmwServices();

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

      OnRegisterUjmwServices();

      bool ujmwOneShot = (args.Length > 0 && string.Equals(args[0], _UjmwKeyword, StringComparison.Ordinal));

      if (ujmwOneShot || string.Equals(Environment.GetEnvironmentVariable("UJMW_STDIO"), "1", StringComparison.Ordinal)) {
        CommandLineWrapper.InvokeFromCommandLine(args);
        return 0;
      }

      ConsoleAdapter consoleAdapter = new ConsoleAdapter();
      OnRegisterConsoleCommands(consoleAdapter);
      consoleAdapter.RegisterInvokationTarget(new WindowsServiceCommands());

      // the console retreats and the UJMW layer owns stdin/stdout from now on (including the already read first line)
      consoleAdapter.RegisterPassThroughKeyword(_UjmwKeyword, (firstLine, input, output) => {
        Console.SetIn(ConsoleAdapter.CreateLineReplayingReader(firstLine, input));
        CommandLineWrapper.ProcessStdIn();
      });

      if (args.Length > 0) {
        return consoleAdapter.InvokeCommand(args);
      }

      // with redirected streams, stdout must stay clean until the first line has been read (UJMW handshake)
      if (ConsoleAdapter.IsConsoleInteractive()) {
        WindowsServiceAdapter.PrintInstallationHints();
      }

      consoleAdapter.EnterConsoleLoop();

      return 0;
    }

  }

}
