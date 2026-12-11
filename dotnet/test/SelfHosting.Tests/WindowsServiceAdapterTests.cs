using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace TemplateNamespace.Tests {

  /// <summary>
  /// Tests for the commandline handling and the side-effect free helpers of the WindowsServiceAdapter.
  /// Private helpers are invoked via reflection, so that the single-file component stays unchanged.
  /// </summary>
  [TestClass]
  public class WindowsServiceAdapterTests {

    private const BindingFlags _PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    #region " TryHandleServiceCommandlineArgs "

    [TestMethod]
    public void TryHandleServiceCommandlineArgs_NullArgs_ReturnsFalse() {

      bool handled = WindowsServiceAdapter.TryHandleServiceCommandlineArgs(null, out int exitCode);

      Assert.IsFalse(handled);
      Assert.AreEqual(0, exitCode);
    }

    [TestMethod]
    public void TryHandleServiceCommandlineArgs_EmptyArgs_ReturnsFalse() {

      bool handled = WindowsServiceAdapter.TryHandleServiceCommandlineArgs(new string[0], out int exitCode);

      Assert.IsFalse(handled);
      Assert.AreEqual(0, exitCode);
    }

    [TestMethod]
    public void TryHandleServiceCommandlineArgs_OnlyApplicationArgs_ReturnsFalse() {

      string[] args = new string[] { "LaunchProfile=SelfHost", "--urls", "http://*:5080", "--start" };

      bool handled = WindowsServiceAdapter.TryHandleServiceCommandlineArgs(args, out int exitCode);

      Assert.IsFalse(handled);
      Assert.AreEqual(0, exitCode);
    }

    [TestMethod]
    public void TryHandleServiceCommandlineArgs_StatusOfUnknownService_ReturnsSuccess() {

      if (!OperatingSystem.IsWindows()) {
        Assert.Inconclusive("Windows only.");
      }

      string[] args = new string[] { "--service-status", "SelfHostingTests_" + Guid.NewGuid().ToString("N") };

      bool handled = WindowsServiceAdapter.TryHandleServiceCommandlineArgs(args, out int exitCode);

      Assert.IsTrue(handled);
      Assert.AreEqual((int)WindowsServiceExitCode.Success, exitCode);
    }

    [TestMethod]
    public void TryHandleServiceCommandlineArgs_OpenFirewallWithoutAdmin_ReturnsAccessDenied() {

      if (!OperatingSystem.IsWindows() || WindowsServiceAdapter.IsAdministrator()) {
        Assert.Inconclusive("Requires a Windows process without administrative privileges (would create a real rule otherwise).");
      }

      string[] args = new string[] { "--open-firewall", "SelfHostingTests_Firewall" };

      bool handled = WindowsServiceAdapter.TryHandleServiceCommandlineArgs(args, out int exitCode);

      Assert.IsTrue(handled);
      Assert.AreEqual((int)WindowsServiceExitCode.AccessDenied, exitCode);
    }

    [TestMethod]
    public void TryHandleServiceCommandlineArgs_CloseFirewallWithoutAdmin_ReturnsAccessDenied() {

      if (!OperatingSystem.IsWindows() || WindowsServiceAdapter.IsAdministrator()) {
        Assert.Inconclusive("Requires a Windows process without administrative privileges (would delete a real rule otherwise).");
      }

      string[] args = new string[] { "--close-firewall", "SelfHostingTests_Firewall" };

      bool handled = WindowsServiceAdapter.TryHandleServiceCommandlineArgs(args, out int exitCode);

      Assert.IsTrue(handled);
      Assert.AreEqual((int)WindowsServiceExitCode.AccessDenied, exitCode);
    }

    [TestMethod]
    public void IsRunningAsWindowsService_InTestRunner_ReturnsFalse() {

      Assert.IsFalse(WindowsServiceAdapter.IsRunningAsWindowsService());
    }

    #endregion

    #region " ParseServiceCommandlineArgs "

    [TestMethod]
    public void Parse_FullInstallCommandline_SplitsAllParts() {

      string[] args = new string[] {
        "--install-service", "MySvc", "My Display", "LaunchProfile=SelfHost",
        "--start", "--start-type", "delayed-auto", "--description", "Some text", "--no-firewall-rule", "--force"
      };

      object[] parsed = Parse(args);

      Assert.AreEqual("--install-service", parsed[1]);
      Assert.AreEqual("MySvc", parsed[2]);
      Assert.AreEqual("My Display", parsed[3]);
      Assert.AreEqual("Some text", parsed[4]);
      Assert.AreEqual("delayed-auto", parsed[5]);
      Assert.IsTrue((bool)parsed[6], "force");
      Assert.IsFalse((bool)parsed[7], "elevate");
      Assert.IsTrue((bool)parsed[8], "start");
      Assert.IsFalse((bool)parsed[9], "pause");
      Assert.IsTrue((bool)parsed[10], "noFirewallRule");
      CollectionAssert.AreEqual(new string[] { "LaunchProfile=SelfHost" }, (string[])parsed[11]);
    }

    [TestMethod]
    public void Parse_InstallWithoutName_ForwardsKeyValueArgument() {

      object[] parsed = Parse(new string[] { "--install-service", "LaunchProfile=SelfHost", "--elevate" });

      Assert.AreEqual("--install-service", parsed[1]);
      Assert.IsNull(parsed[2]);
      Assert.IsNull(parsed[3]);
      Assert.IsTrue((bool)parsed[7], "elevate");
      CollectionAssert.AreEqual(new string[] { "LaunchProfile=SelfHost" }, (string[])parsed[11]);
    }

    [TestMethod]
    public void Parse_UninstallTakesOnlyOnePositionalArgument() {

      object[] parsed = Parse(new string[] { "--uninstall-service", "MySvc", "Other", "--remove-ca" });

      Assert.AreEqual("--uninstall-service", parsed[1]);
      Assert.AreEqual("MySvc", parsed[2]);
      Assert.IsNull(parsed[3]);
      CollectionAssert.AreEqual(new string[] { "Other", "--remove-ca" }, (string[])parsed[11]);
    }

    [TestMethod]
    public void Parse_CommandIsCaseInsensitiveAndNormalized() {

      object[] parsed = Parse(new string[] { "--OPEN-FIREWALL", "MyRule" });

      Assert.AreEqual("--open-firewall", parsed[1]);
      Assert.AreEqual("MyRule", parsed[2]);
    }

    [TestMethod]
    public void Parse_OptionEndsPositionalArguments() {

      object[] parsed = Parse(new string[] { "--install-service", "--start", "MySvc" });

      Assert.IsNull(parsed[2]);
      Assert.IsTrue((bool)parsed[8], "start");
      CollectionAssert.AreEqual(new string[] { "MySvc" }, (string[])parsed[11]);
    }

    [TestMethod]
    public void Parse_NoServiceCommand_ReturnsNullCommand() {

      object[] parsed = Parse(new string[] { "--force", "LaunchProfile=Local" });

      Assert.IsNull(parsed[1]);
    }

    #endregion

    #region " Path and quoting helpers "

    [TestMethod]
    public void ExtractExecutablePath_QuotedWithArguments_ReturnsPath() {

      string result = (string)InvokePrivate("ExtractExecutablePath", "\"C:\\Program Files\\App\\App.exe\" LaunchProfile=SelfHost");

      Assert.AreEqual(@"C:\Program Files\App\App.exe", result);
    }

    [TestMethod]
    public void ExtractExecutablePath_UnquotedWithBlanksAndArguments_CutsAfterExe() {

      string result = (string)InvokePrivate("ExtractExecutablePath", @"C:\Program Files\App\App.exe --flag");

      Assert.AreEqual(@"C:\Program Files\App\App.exe", result);
    }

    [TestMethod]
    public void ExtractExecutablePath_WithoutExeExtension_CutsAtFirstBlank() {

      string result = (string)InvokePrivate("ExtractExecutablePath", @"C:\tools\app arg");

      Assert.AreEqual(@"C:\tools\app", result);
    }

    [TestMethod]
    public void ExtractExecutablePath_UnterminatedQuote_ReturnsRemainder() {

      string result = (string)InvokePrivate("ExtractExecutablePath", "\"C:\\tools\\app.exe");

      Assert.AreEqual(@"C:\tools\app.exe", result);
    }

    [TestMethod]
    public void ExtractExecutablePath_Blank_ReturnsNull() {

      Assert.IsNull(InvokePrivate("ExtractExecutablePath", new object[] { null }));
      Assert.IsNull(InvokePrivate("ExtractExecutablePath", "   "));
    }

    [TestMethod]
    public void IsSameExecutable_DifferentCasingAndRelativeSegments_ReturnsTrue() {

      Assert.IsTrue((bool)InvokePrivate("IsSameExecutable", @"C:\Apps\Svc.exe", @"c:\apps\SVC.EXE"));
      Assert.IsTrue((bool)InvokePrivate("IsSameExecutable", @"C:\Apps\..\Apps\Svc.exe", @"C:\Apps\Svc.exe"));
    }

    [TestMethod]
    public void IsSameExecutable_DifferentOrMissingPaths_ReturnsFalse() {

      Assert.IsFalse((bool)InvokePrivate("IsSameExecutable", @"C:\Apps\Svc.exe", @"C:\Other\Svc.exe"));
      Assert.IsFalse((bool)InvokePrivate("IsSameExecutable", null, @"C:\Apps\Svc.exe"));
      Assert.IsFalse((bool)InvokePrivate("IsSameExecutable", @"C:\Apps\Svc.exe", ""));
    }

    [TestMethod]
    public void QuoteArgument_AppliesWindowsQuotingRules() {

      Assert.AreEqual("abc", InvokePrivate("QuoteArgument", "abc"));
      Assert.AreEqual("\"\"", InvokePrivate("QuoteArgument", ""));
      Assert.AreEqual("\"a b\"", InvokePrivate("QuoteArgument", "a b"));
      Assert.AreEqual("\"a\\\"b\"", InvokePrivate("QuoteArgument", "a\"b"));
      Assert.AreEqual("\"C:\\with space\\\\\"", InvokePrivate("QuoteArgument", "C:\\with space\\"));
      Assert.AreEqual(@"C:\no\space\", InvokePrivate("QuoteArgument", @"C:\no\space\"));
    }

    [TestMethod]
    public void JoinArguments_QuotesOnlyWhereNecessary() {

      IEnumerable<string> arguments = new string[] { "LaunchProfile=SelfHost", "My Display", "x" };

      string result = (string)InvokePrivate("JoinArguments", arguments);

      Assert.AreEqual("LaunchProfile=SelfHost \"My Display\" x", result);
    }

    #endregion

    #region " WindowsServiceInstallContext "

    [TestMethod]
    public void InstallContext_NullArrays_AreReplacedByEmptyArrays() {

      WindowsServiceInstallContext context = new WindowsServiceInstallContext("Svc", @"C:\Svc.exe", null, null);

      Assert.AreEqual("Svc", context.ServiceName);
      Assert.AreEqual(@"C:\Svc.exe", context.ExecutablePath);
      Assert.IsNotNull(context.ServiceArguments);
      Assert.IsNotNull(context.CommandlineArgs);
      Assert.AreEqual(0, context.ServiceArguments.Length);
      Assert.AreEqual(0, context.CommandlineArgs.Length);
      Assert.IsFalse(context.HasSwitch("--remove-ca"));
    }

    [TestMethod]
    public void InstallContext_HasSwitch_IsCaseInsensitiveAndExact() {

      WindowsServiceInstallContext context = new WindowsServiceInstallContext(
        "Svc", @"C:\Svc.exe", new string[] { "LaunchProfile=SelfHost" }, new string[] { "--uninstall-service", "--REMOVE-CA" }
      );

      Assert.IsTrue(context.HasSwitch("--remove-ca"));
      Assert.IsFalse(context.HasSwitch("--remove"));
      Assert.IsFalse(context.HasSwitch("LaunchProfile=SelfHost"));
    }

    #endregion

    #region " Helpers "

    /// <summary>
    /// Invokes the private 'ParseServiceCommandlineArgs' and returns the parameter array
    /// (index 1..11: command, serviceName, displayName, description, startType, force, elevate, start, pause, noFirewallRule, forwardedArgs).
    /// </summary>
    private static object[] Parse(string[] args) {

      MethodInfo method = typeof(WindowsServiceAdapter).GetMethod("ParseServiceCommandlineArgs", _PrivateStatic);
      Assert.IsNotNull(method, "ParseServiceCommandlineArgs not found");

      object[] parameters = new object[12];
      parameters[0] = args;

      method.Invoke(null, parameters);

      return parameters;
    }

    /// <summary>
    /// Invokes a private static helper of the WindowsServiceAdapter by name.
    /// </summary>
    private static object InvokePrivate(string methodName, params object[] parameters) {

      MethodInfo method = typeof(WindowsServiceAdapter).GetMethod(methodName, _PrivateStatic);
      Assert.IsNotNull(method, methodName + " not found");

      return method.Invoke(null, parameters);
    }

    #endregion

  }

}
