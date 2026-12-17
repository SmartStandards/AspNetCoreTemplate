using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;

namespace TemplateNamespace.Tests {

  /// <summary>
  /// Tests for the evaluation of the setting 'ProdMode' ('SmartStandardsProdModeExtensions.IsProdMode').
  /// </summary>
  [TestClass]
  public class ProdModeTests {

    private static IConfiguration CreateConfig(string prodModeValue) {

      Dictionary<string, string> values = new Dictionary<string, string>();
      if (prodModeValue != null) {
        values["ProdMode"] = prodModeValue;
      }

      return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [TestMethod]
    [DataRow("Development")]
    [DataRow("Dev")]
    [DataRow("Local")]
    [DataRow("Internal")]
    [DataRow("Private")]
    [DataRow("private")]
    [DataRow("INTERNAL")]
    public void IsProdMode_SettingMissing_WellKnownNonProdEnvironment_IsFalse(string environmentName) {

      Assert.IsFalse(CreateConfig(null).IsProdMode(environmentName));

    }

    [TestMethod]
    [DataRow("Production")]
    [DataRow("Public")]
    [DataRow("Staging")]
    [DataRow("SonderLockeBlau")]
    [DataRow("")]
    [DataRow(null)]
    public void IsProdMode_SettingMissing_OtherEnvironment_IsTrue(string environmentName) {

      Assert.IsTrue(CreateConfig(null).IsProdMode(environmentName));

    }

    [TestMethod]
    public void IsProdMode_ExplicitSetting_WinsOverEnvironment() {

      Assert.IsTrue(CreateConfig("true").IsProdMode("Private"));
      Assert.IsFalse(CreateConfig("False").IsProdMode("Production"));

    }

    [TestMethod]
    public void IsProdMode_InvalidSetting_Throws() {

      Assert.ThrowsExactly<InvalidOperationException>(
        () => CreateConfig("yes").IsProdMode("Production")
      );

    }

    [TestMethod]
    [DataRow("Development")]
    [DataRow("development")]
    public void IsProdMode_TrueWithDevelopmentEnvironment_Throws(string environmentName) {

      InvalidOperationException ex = Assert.ThrowsExactly<InvalidOperationException>(
        () => CreateConfig("true").IsProdMode(environmentName)
      );

      StringAssert.Contains(ex.Message, "ProdMode");

    }

    [TestMethod]
    public void IsProdMode_FalseWithDevelopmentEnvironment_IsAllowed() {

      Assert.IsFalse(CreateConfig("false").IsProdMode("Development"));

    }

    [TestMethod]
    public void ApplyDevelopmentDefaults_PrivateWithoutSetting_ValidatesDependencies() {

      WebApplicationBuilder builder = WebApplication.CreateBuilder(
        new WebApplicationOptions { EnvironmentName = "Private" }
      );

      Assert.IsTrue(builder.ApplyDevelopmentDefaultsUnlessProdMode());

      builder.Services.AddSingleton<ProdModeTestConsumer>();

      //'ValidateOnBuild' detects the unresolvable dependency already during 'Build()'
      Assert.ThrowsExactly<AggregateException>(() => builder.Build());

    }

    [TestMethod]
    public void ApplyDevelopmentDefaults_Production_DoesNothing() {

      WebApplicationBuilder builder = WebApplication.CreateBuilder(
        new WebApplicationOptions { EnvironmentName = "Production" }
      );

      Assert.IsFalse(builder.ApplyDevelopmentDefaultsUnlessProdMode());

      builder.Services.AddSingleton<ProdModeTestConsumer>();

      builder.Build();

    }

    [TestMethod]
    public void ApplyDevelopmentDefaults_DevelopmentWithProdModeTrue_Throws() {

      WebApplicationBuilder builder = WebApplication.CreateBuilder(
        new WebApplicationOptions { EnvironmentName = "Development" }
      );
      builder.Configuration["ProdMode"] = "true";

      Assert.ThrowsExactly<InvalidOperationException>(() => builder.ApplyDevelopmentDefaultsUnlessProdMode());

    }

  }

  /// <summary>
  /// Service with an unresolvable dependency (for the DI validation tests).
  /// </summary>
  public class ProdModeTestConsumer {

    public ProdModeTestConsumer(IProdModeTestMissingDependency dependency) {
    }

  }

  /// <summary>
  /// Never registered.
  /// </summary>
  public interface IProdModeTestMissingDependency {
  }

}
