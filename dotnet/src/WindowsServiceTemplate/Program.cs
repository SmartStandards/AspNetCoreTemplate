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

  // Program.cs = application specific half (workers + console commands);
  // the stable hosting half (Main) lives in 'Program.Main.cs'.

  public static partial class Program {

    /// <summary>
    /// Creates the workers which are executed in service and foreground mode.
    /// </summary>
    public static Action<CancellationToken>[] CreateWorkers() {

      DemoWorker demoWorker = new DemoWorker(TimeSpan.FromSeconds(5));
      return new Action<CancellationToken>[] { demoWorker.Run };
    }

    /// <summary>
    /// Registers the application specific commands of the interactive console / one-shot invocation.
    /// </summary>
    static partial void OnRegisterConsoleCommands(ConsoleAdapter consoleAdapter) {

      consoleAdapter.Title = "TemplateWindowsService (interactive mode)";
      consoleAdapter.RegisterInvokationTarget(new DemoCommands());

    }

  }

}
