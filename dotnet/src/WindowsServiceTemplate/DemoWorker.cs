using System;
using System.Diagnostics;
using System.Threading;

namespace TemplateNamespace {

  /// <summary>
  /// Demo worker which writes a heartbeat until it is cancelled.
  /// </summary>
  public class DemoWorker {

    private readonly TimeSpan _Interval;

    /// <summary>
    /// Creates a worker with the given heartbeat interval.
    /// </summary>
    public DemoWorker(TimeSpan interval) {
      _Interval = interval;
    }

    /// <summary>
    /// Runs until the cancellation token is cancelled.
    /// </summary>
    public void Run(CancellationToken cancellationToken) {

      int counter = 0;

      while (!cancellationToken.IsCancellationRequested) {

        counter++;
        string message = "DemoWorker heartbeat #" + counter.ToString() + " at " + DateTime.Now.ToString("HH:mm:ss");
        Trace.TraceInformation(message);

        if (Environment.UserInteractive) {
          Console.WriteLine(message);
        }

        cancellationToken.WaitHandle.WaitOne(_Interval);
      }

    }

  }

}
