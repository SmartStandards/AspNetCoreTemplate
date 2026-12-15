using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SelfHosting;
using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;

namespace TemplateNamespace.Tests {

  /// <summary>
  /// Tests for the generic self-hosting convenience of SmartStandardsSelfHosting
  /// (content root evaluation, certificate mode evaluation, HTTPS URL removal).
  /// Not parallelized, because the current directory and the EXE directory are process-wide state.
  /// </summary>
  [TestClass]
  [DoNotParallelize]
  public class SmartStandardsSelfHostingTests {

    private string _TempDirectory;

    private string _OriginalCurrentDirectory;

    /// <summary>
    /// Creates an empty temporary directory and remembers the current directory.
    /// </summary>
    [TestInitialize]
    public void Initialize() {

      _OriginalCurrentDirectory = Directory.GetCurrentDirectory();
      _TempDirectory = Path.Combine(Path.GetTempPath(), "SelfHostingTests_" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(_TempDirectory);
    }

    /// <summary>
    /// Restores the current directory and removes the temporary directory.
    /// </summary>
    [TestCleanup]
    public void Cleanup() {

      Directory.SetCurrentDirectory(_OriginalCurrentDirectory);

      if (Directory.Exists(_TempDirectory)) {
        Directory.Delete(_TempDirectory, true);
      }

    }

    #region " TryEvaluateSelfHostingContentRoot "

    [TestMethod]
    public void ContentRoot_ExplicitContentRootArgument_IsRespected() {

      Directory.SetCurrentDirectory(_TempDirectory);

      string[][] variants = new string[][] {
        new string[] { "--contentRoot", @"C:\x" },
        new string[] { "contentRoot=C:\\x" },
        new string[] { "/contentRoot", @"C:\x" }
      };

      foreach (string[] args in variants) {
        bool moved = SmartStandardsSelfHosting.TryEvaluateSelfHostingContentRoot(args, out string contentRoot);
        Assert.IsFalse(moved, string.Join(" ", args));
        Assert.IsNull(contentRoot);
      }

    }

    [TestMethod]
    public void ContentRoot_CurrentDirectoryWithAppsettings_IsKept() {

      File.WriteAllText(Path.Combine(_TempDirectory, "appsettings.json"), "{}");
      Directory.SetCurrentDirectory(_TempDirectory);

      bool moved = SmartStandardsSelfHosting.TryEvaluateSelfHostingContentRoot(new string[0], out string contentRoot);

      Assert.IsFalse(moved);
      Assert.IsNull(contentRoot);
    }

    [TestMethod]
    public void ContentRoot_NoAppsettingsAnywhere_IsKept() {

      string exeAppsettings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");

      if (File.Exists(exeAppsettings)) {
        Assert.Inconclusive("The test output directory unexpectedly contains an 'appsettings.json'.");
      }

      Directory.SetCurrentDirectory(_TempDirectory);

      bool moved = SmartStandardsSelfHosting.TryEvaluateSelfHostingContentRoot(null, out string contentRoot);

      Assert.IsFalse(moved);
      Assert.IsNull(contentRoot);
    }

    [TestMethod]
    public void ContentRoot_OnlyExeDirectoryWithAppsettings_MovesToExeDirectory() {

      string exeAppsettings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");

      if (File.Exists(exeAppsettings)) {
        Assert.Inconclusive("The test output directory unexpectedly contains an 'appsettings.json'.");
      }

      Directory.SetCurrentDirectory(_TempDirectory);
      File.WriteAllText(exeAppsettings, "{}");

      try {

        bool moved = SmartStandardsSelfHosting.TryEvaluateSelfHostingContentRoot(new string[] { "LaunchProfile=SelfHost" }, out string contentRoot);

        Assert.IsTrue(moved);
        Assert.AreEqual(AppContext.BaseDirectory, contentRoot);

      } finally {
        File.Delete(exeAppsettings);
      }

    }

    #endregion

    #region " Certificate mode / Kestrel endpoint certificates "

    [TestMethod]
    public void GetConfiguredSelfHostingCertificateMode_ReturnsTrimmedValueOrEmpty() {

      Assert.AreEqual(string.Empty, SmartStandardsSelfHosting.GetConfiguredSelfHostingCertificateMode(BuildConfiguration(null)));

      IConfiguration blank = BuildConfiguration(new Dictionary<string, string> { { "SelfHosting:Certificate:Mode", "   " } });
      Assert.AreEqual(string.Empty, SmartStandardsSelfHosting.GetConfiguredSelfHostingCertificateMode(blank));

      IConfiguration padded = BuildConfiguration(new Dictionary<string, string> { { "SelfHosting:Certificate:Mode", " AutoGenerate " } });
      Assert.AreEqual("AutoGenerate", SmartStandardsSelfHosting.GetConfiguredSelfHostingCertificateMode(padded));
    }

    [TestMethod]
    public void HasExplicitKestrelEndpointCertificate_DetectsOnlyEndpointsWithCertificate() {

      IConfiguration none = BuildConfiguration(null);
      Assert.IsFalse(SmartStandardsSelfHosting.HasExplicitKestrelEndpointCertificate(none));

      IConfiguration withoutCertificate = BuildConfiguration(new Dictionary<string, string> {
        { "Kestrel:Endpoints:Https:Url", "https://*:5443" }
      });
      Assert.IsFalse(SmartStandardsSelfHosting.HasExplicitKestrelEndpointCertificate(withoutCertificate));

      IConfiguration withCertificate = BuildConfiguration(new Dictionary<string, string> {
        { "Kestrel:Endpoints:Http:Url", "http://*:5080" },
        { "Kestrel:Endpoints:Https:Url", "https://*:5443" },
        { "Kestrel:Endpoints:Https:Certificate:Path", "server.pfx" }
      });
      Assert.IsTrue(SmartStandardsSelfHosting.HasExplicitKestrelEndpointCertificate(withCertificate));
    }

    #endregion

    #region " RemoveHttpsUrls "

    [TestMethod]
    public void RemoveHttpsUrls_MixedUrls_KeepsHttpOnly() {

      WebApplicationBuilder builder = this.CreateIsolatedBuilder(null);
      builder.WebHost.UseUrls("https://*:5443", "http://*:5080");

      builder.RemoveHttpsUrls("test");

      Assert.AreEqual("http://*:5080", builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey));
    }

    [TestMethod]
    public void RemoveHttpsUrls_OnlyHttpsUrls_FallsBackToLocalhost5000() {

      WebApplicationBuilder builder = this.CreateIsolatedBuilder(null);
      builder.WebHost.UseUrls("HTTPS://*:5443");

      builder.RemoveHttpsUrls("test");

      Assert.AreEqual("http://localhost:5000", builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey));
    }

    [TestMethod]
    public void RemoveHttpsUrls_OnlyHttpUrls_LeavesUrlsUntouched() {

      WebApplicationBuilder builder = this.CreateIsolatedBuilder(null);
      builder.WebHost.UseUrls("http://*:5080", "http://localhost:5081");

      builder.RemoveHttpsUrls("test");

      Assert.AreEqual("http://*:5080;http://localhost:5081", builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey));
    }

    [TestMethod]
    public void RemoveHttpsUrls_NoUrls_DoesNothing() {

      WebApplicationBuilder builder = this.CreateIsolatedBuilder(null);
      string before = builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey);

      builder.RemoveHttpsUrls("test");

      Assert.AreEqual(before, builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey));
    }

    #endregion

    #region " LaunchProfileHelper.EvaluateListeningUrlsFromCommandlineArgs "

    [TestMethod]
    public void EvaluateListeningUrls_UrlsArgument_WinsOverEverything() {

      string[] urls;
      string source;

      LaunchProfileHelper.EvaluateListeningUrlsFromCommandlineArgs(
        new string[] { "LaunchProfile=DoesNotMatter", "--urls", "http://*:1234; https://*:1235" }, out urls, out source
      );

      CollectionAssert.AreEqual(new string[] { "http://*:1234", "https://*:1235" }, urls);
      StringAssert.Contains(source, "--urls");

      LaunchProfileHelper.EvaluateListeningUrlsFromCommandlineArgs(
        new string[] { "--urls=http://*:4711" }, out urls, out source
      );

      CollectionAssert.AreEqual(new string[] { "http://*:4711" }, urls);
    }

    [TestMethod]
    public void EvaluateListeningUrls_NothingGiven_ReturnsAspNetCoreDefault() {

      string[] urls;
      string source;

      LaunchProfileHelper.EvaluateListeningUrlsFromCommandlineArgs(new string[0], out urls, out source);

      CollectionAssert.AreEqual(new string[] { "http://localhost:5000" }, urls);
      StringAssert.Contains(source, "default");
    }

    #endregion

    #region " UseConfiguredSelfHostingCertificate "

    [TestMethod]
    public void UseConfiguredCertificate_ModeNone_RemovesHttpsUrls() {

      WebApplicationBuilder builder = this.CreateIsolatedBuilder(new Dictionary<string, string> {
        { "SelfHosting:Certificate:Mode", "none" }
      });
      builder.WebHost.UseUrls("https://*:5443", "http://*:5080");

      bool applied = builder.UseConfiguredSelfHostingCertificate();

      Assert.IsFalse(applied);
      Assert.AreEqual("http://*:5080", builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey));
    }

    [TestMethod]
    public void UseConfiguredCertificate_MissingOrForeignMode_IsNoOp() {

      string[] modes = new string[] { null, "", "Default", "AutoGenerate" };

      foreach (string mode in modes) {

        Dictionary<string, string> settings = new Dictionary<string, string>();

        if (mode != null) {
          settings.Add("SelfHosting:Certificate:Mode", mode);
        }

        WebApplicationBuilder builder = this.CreateIsolatedBuilder(settings);
        builder.WebHost.UseUrls("https://*:5443");

        bool applied = builder.UseConfiguredSelfHostingCertificate();

        Assert.IsFalse(applied, "mode: " + mode);
        Assert.AreEqual("https://*:5443", builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey), "mode: " + mode);
      }

    }

    [TestMethod]
    public void UseConfiguredCertificate_ExplicitKestrelCertificateWins() {

      WebApplicationBuilder builder = this.CreateIsolatedBuilder(new Dictionary<string, string> {
        { "SelfHosting:Certificate:Mode", "None" },
        { "Kestrel:Endpoints:Https:Url", "https://*:5443" },
        { "Kestrel:Endpoints:Https:Certificate:Path", "server.pfx" }
      });
      builder.WebHost.UseUrls("https://*:5443");

      bool applied = builder.UseConfiguredSelfHostingCertificate();

      Assert.IsFalse(applied);
      Assert.AreEqual("https://*:5443", builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey));
    }

    [TestMethod]
    public void UseConfiguredCertificate_ModeFileWithoutPath_Throws() {

      WebApplicationBuilder builder = this.CreateIsolatedBuilder(new Dictionary<string, string> {
        { "SelfHosting:Certificate:Mode", "File" }
      });

      Assert.ThrowsExactly<InvalidOperationException>(
        () => {
          builder.UseConfiguredSelfHostingCertificate();
        }
      );

    }

    [TestMethod]
    public void UseConfiguredCertificate_ModeStoreWithUnknownThumbprint_Throws() {

      WebApplicationBuilder builder = this.CreateIsolatedBuilder(new Dictionary<string, string> {
        { "SelfHosting:Certificate:Mode", "Store" },
        { "SelfHosting:Certificate:StoreThumbprint", "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" }
      });

      Assert.ThrowsExactly<InvalidOperationException>(
        () => {
          builder.UseConfiguredSelfHostingCertificate();
        }
      );

    }

    #endregion

    #region " Helpers "

    /// <summary>
    /// Creates a builder with an empty temporary content root (no appsettings files) plus the given in-memory settings.
    /// </summary>
    private WebApplicationBuilder CreateIsolatedBuilder(Dictionary<string, string> settings) {

      WebApplicationOptions options = new WebApplicationOptions {
        Args = new string[0],
        ContentRootPath = _TempDirectory
      };

      WebApplicationBuilder builder = WebApplication.CreateBuilder(options);

      if (settings != null) {
        builder.Configuration.AddInMemoryCollection(settings);
      }

      return builder;
    }

    /// <summary>
    /// Builds an in-memory configuration.
    /// </summary>
    private static IConfiguration BuildConfiguration(Dictionary<string, string> settings) {

      if (settings == null) {
        settings = new Dictionary<string, string>();
      }

      return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    #endregion

  }

}
