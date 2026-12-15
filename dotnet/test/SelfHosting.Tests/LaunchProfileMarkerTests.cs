using Microsoft.AspNetCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;

namespace TemplateNamespace.Tests {

  /// <summary>
  /// Tests for the launch profile marker file ('LaunchProfile.marker' next to the EXE),
  /// which is written by 'ConfigureService LaunchProfile=name'.
  /// Not parallelized, because the marker file lives in the (shared) EXE directory.
  /// </summary>
  [TestClass]
  [DoNotParallelize]
  public class LaunchProfileMarkerTests {

    /// <summary>
    /// Removes a marker file possibly left by a test.
    /// </summary>
    [TestCleanup]
    public void Cleanup() {

      LaunchProfileHelper.WriteLaunchProfileMarker(null);

    }

    [TestMethod]
    public void LaunchProfileMarker_WrittenProfile_IsUsedWithoutArgument() {

      if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS"))) {
        Assert.Inconclusive("'ASPNETCORE_URLS' is set, the marker file is ignored by design.");
      }

      LaunchProfileHelper.WriteLaunchProfileMarker("SelfHost");

      bool picked = LaunchProfileHelper.TryPickLaunchProfileFromCommandlineArgs(new string[0], out string launchProfile);

      Assert.IsTrue(picked);
      Assert.AreEqual("SelfHost", launchProfile);
    }

    [TestMethod]
    public void LaunchProfileMarker_ExplicitArgument_WinsOverMarker() {

      LaunchProfileHelper.WriteLaunchProfileMarker("SelfHost");

      bool picked = LaunchProfileHelper.TryPickLaunchProfileFromCommandlineArgs(
        new string[] { "LaunchProfile=Local" }, out string launchProfile
      );

      Assert.IsTrue(picked);
      Assert.AreEqual("Local", launchProfile);

      bool pickedEmpty = LaunchProfileHelper.TryPickLaunchProfileFromCommandlineArgs(
        new string[] { "LaunchProfile=" }, out string emptyProfile
      );

      Assert.IsFalse(pickedEmpty, "an explicit empty 'LaunchProfile=' disables the marker file");
      Assert.IsNull(emptyProfile);
    }

    [TestMethod]
    public void LaunchProfileMarker_EmptyValue_DeletesMarkerFile() {

      LaunchProfileHelper.WriteLaunchProfileMarker("  SelfHost  ");

      Assert.IsTrue(LaunchProfileHelper.TryReadLaunchProfileMarker(out string persistedProfile));
      Assert.AreEqual("SelfHost", persistedProfile);

      LaunchProfileHelper.WriteLaunchProfileMarker("");

      Assert.IsFalse(File.Exists(LaunchProfileHelper.GetLaunchProfileMarkerFullFileName()));
      Assert.IsFalse(LaunchProfileHelper.TryReadLaunchProfileMarker(out persistedProfile));
    }

    [TestMethod]
    public void LaunchProfileMarker_NoMarkerAndNoArgument_PicksNothing() {

      bool picked = LaunchProfileHelper.TryPickLaunchProfileFromCommandlineArgs(new string[0], out string launchProfile);

      Assert.IsFalse(picked);
      Assert.IsNull(launchProfile);
    }

  }

}
