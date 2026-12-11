using Microsoft.Extensions.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TemplateNamespace.Tests {

  /// <summary>
  /// Tests for the settings and the side-effect free parts of the SelfHostingCertificateGenerator.
  /// Certificates are only created in memory (ephemeral keys) - nothing is written to any certificate store.
  /// Private helpers are invoked via reflection, so that the single-file component stays unchanged.
  /// </summary>
  [TestClass]
  public class SelfHostingCertificateGeneratorTests {

    private const BindingFlags _PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    #region " SelfHostingCertificateSettings "

    [TestMethod]
    public void Settings_EmptyConfiguration_UsesDefaults() {

      SelfHostingCertificateSettings settings = SelfHostingCertificateSettings.FromConfiguration(BuildConfiguration(null));

      Assert.AreEqual(string.Empty, settings.Mode);
      Assert.IsFalse(settings.IsAutoGenerate);
      Assert.AreEqual(0, settings.AdditionalHostNames.Length);
      Assert.AreEqual(string.Empty, settings.CaName);
      Assert.AreEqual(397, settings.ServerCertificateValidityDays);
      Assert.AreEqual(string.Empty, settings.ExportCaTo);
    }

    [TestMethod]
    public void Settings_FullConfiguration_IsRead() {

      IConfiguration configuration = BuildConfiguration(new Dictionary<string, string> {
        { "SelfHosting:Certificate:Mode", "autogenerate" },
        { "SelfHosting:Certificate:AdditionalHostNames:0", "api.example.local" },
        { "SelfHosting:Certificate:AdditionalHostNames:1", "  " },
        { "SelfHosting:Certificate:AdditionalHostNames:2", "10.0.0.5" },
        { "SelfHosting:Certificate:CaName", "  My CA  " },
        { "SelfHosting:Certificate:ServerCertificateValidityDays", "100" },
        { "SelfHosting:Certificate:ExportCaTo", @" C:\Export " }
      });

      SelfHostingCertificateSettings settings = SelfHostingCertificateSettings.FromConfiguration(configuration);

      Assert.IsTrue(settings.IsAutoGenerate);
      CollectionAssert.AreEqual(new string[] { "api.example.local", "10.0.0.5" }, settings.AdditionalHostNames);
      Assert.AreEqual("My CA", settings.CaName);
      Assert.AreEqual(100, settings.ServerCertificateValidityDays);
      Assert.AreEqual(@"C:\Export", settings.ExportCaTo);
    }

    [TestMethod]
    public void Settings_ValidityDays_IsLimitedTo397AndIgnoresInvalidValues() {

      IConfiguration tooLong = BuildConfiguration(new Dictionary<string, string> {
        { "SelfHosting:Certificate:ServerCertificateValidityDays", "825" }
      });
      Assert.AreEqual(397, SelfHostingCertificateSettings.FromConfiguration(tooLong).ServerCertificateValidityDays);

      IConfiguration negative = BuildConfiguration(new Dictionary<string, string> {
        { "SelfHosting:Certificate:ServerCertificateValidityDays", "-5" }
      });
      Assert.AreEqual(397, SelfHostingCertificateSettings.FromConfiguration(negative).ServerCertificateValidityDays);
    }

    [TestMethod]
    public void Settings_IsAutoGenerate_OnlyForModeAutoGenerate() {

      SelfHostingCertificateSettings settings = new SelfHostingCertificateSettings();

      settings.Mode = "AUTOGENERATE";
      Assert.IsTrue(settings.IsAutoGenerate);

      settings.Mode = "Store";
      Assert.IsFalse(settings.IsAutoGenerate);

      settings.Mode = "None";
      Assert.IsFalse(settings.IsAutoGenerate);
    }

    [TestMethod]
    public void Settings_LoadForArguments_WithoutAppsettings_IsNotAutoGenerate() {

      if (File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))) {
        Assert.Inconclusive("The test output directory unexpectedly contains an 'appsettings.json'.");
      }

      SelfHostingCertificateSettings settings = SelfHostingCertificateSettings.LoadForArguments(null);

      Assert.IsFalse(settings.IsAutoGenerate);
    }

    [TestMethod]
    public void EnsureForInstallation_ModeNotAutoGenerate_SucceedsWithoutAction() {

      if (File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))) {
        Assert.Inconclusive("The test output directory unexpectedly contains an 'appsettings.json'.");
      }

      Assert.IsTrue(SelfHostingCertificateGenerator.EnsureForInstallation(new string[] { "LaunchProfile=Unknown" }));
    }

    #endregion

    #region " Subject alternative names "

    [TestMethod]
    public void EvaluateSubjectAlternativeNames_ContainsHostLocalhostLoopbackAndAliases() {

      SelfHostingCertificateSettings settings = new SelfHostingCertificateSettings();
      settings.AdditionalHostNames = new string[] { " API.Example.Local ", "localhost", "10.0.0.5", "127.0.0.1" };

      EvaluateNames(settings, out string[] hostNames, out IPAddress[] ipAddresses);

      Assert.AreEqual(Dns.GetHostName().ToLowerInvariant(), hostNames[0], "primary host name");
      CollectionAssert.Contains(hostNames, "localhost");
      CollectionAssert.Contains(hostNames, "api.example.local");
      Assert.AreEqual(hostNames.Length, hostNames.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "host names are distinct");

      CollectionAssert.Contains(ipAddresses, IPAddress.Loopback);
      CollectionAssert.Contains(ipAddresses, IPAddress.IPv6Loopback);
      CollectionAssert.Contains(ipAddresses, IPAddress.Parse("10.0.0.5"));
      Assert.AreEqual(ipAddresses.Length, ipAddresses.Distinct().Count(), "ip addresses are distinct");
      CollectionAssert.DoesNotContain(hostNames, "10.0.0.5");
    }

    #endregion

    #region " Name constraints "

    [TestMethod]
    public void NameConstraints_RoundTrip_ReturnsAllPermittedNames() {

      string[] hostNames = new string[] { "myhost", "myhost.corp.local", "localhost" };
      IPAddress[] ipAddresses = new IPAddress[] { IPAddress.Loopback, IPAddress.IPv6Loopback, IPAddress.Parse("10.0.0.5") };

      X509Extension extension = BuildNameConstraints(hostNames, ipAddresses);

      Assert.AreEqual("2.5.29.30", extension.Oid.Value);
      Assert.IsTrue(extension.Critical, "name constraints must be critical");

      using (X509Certificate2 ca = CreateEphemeralCa("CN=Test CA", extension)) {

        HashSet<string> permitted = (HashSet<string>)InvokePrivate("ReadNameConstraints", ca);
        HashSet<string> expected = (HashSet<string>)InvokePrivate("BuildNameKeys", hostNames, ipAddresses);

        Assert.IsTrue(expected.SetEquals(permitted), "permitted: " + string.Join(", ", permitted));
      }

    }

    [TestMethod]
    public void NameConstraints_LeafOutsidePermittedNames_IsRejectedByChainValidation() {

      if (!OperatingSystem.IsWindows()) {
        Assert.Inconclusive("Name constraint enforcement is verified with the Windows chain engine.");
      }

      X509Extension constraints = BuildNameConstraints(new string[] { "myhost", "localhost" }, new IPAddress[] { IPAddress.Loopback });

      using (RSA caKey = RSA.Create(2048))
      using (X509Certificate2 ca = CreateEphemeralCa("CN=Constraint Test CA", constraints, caKey))
      using (X509Certificate2 allowedLeaf = CreateLeaf(ca, caKey, "myhost"))
      using (X509Certificate2 foreignLeaf = CreateLeaf(ca, caKey, "www.bank.example")) {

        Assert.IsTrue(BuildChain(allowedLeaf, ca, out X509ChainStatusFlags allowedFlags), "allowed leaf: " + allowedFlags);
        Assert.IsFalse(BuildChain(foreignLeaf, ca, out X509ChainStatusFlags foreignFlags), "foreign leaf must be rejected");
        Assert.IsTrue(
          foreignFlags.HasFlag(X509ChainStatusFlags.HasNotPermittedNameConstraint) ||
          foreignFlags.HasFlag(X509ChainStatusFlags.HasExcludedNameConstraint) ||
          foreignFlags.HasFlag(X509ChainStatusFlags.HasNotSupportedNameConstraint),
          "flags: " + foreignFlags
        );
      }

    }

    #endregion

    #region " Issuer and SAN lookup "

    [TestMethod]
    public void IsIssuedBy_LeafOfCa_ReturnsTrue_OtherCombinations_ReturnFalse() {

      using (RSA caKey = RSA.Create(2048))
      using (RSA otherCaKey = RSA.Create(2048))
      using (X509Certificate2 ca = CreateEphemeralCa("CN=Issuer Test CA", null, caKey))
      using (X509Certificate2 otherCaWithSameName = CreateEphemeralCa("CN=Issuer Test CA", null, otherCaKey))
      using (X509Certificate2 leaf = CreateLeaf(ca, caKey, "myhost")) {

        Assert.IsTrue((bool)InvokePrivate("IsIssuedBy", leaf, ca));
        Assert.IsFalse((bool)InvokePrivate("IsIssuedBy", ca, ca), "the CA itself is no server certificate");
        Assert.IsFalse((bool)InvokePrivate("IsIssuedBy", leaf, otherCaWithSameName), "same subject, other key");
      }

    }

    [TestMethod]
    public void ReadSubjectAlternativeNames_ReturnsDnsAndIpKeys() {

      using (RSA caKey = RSA.Create(2048))
      using (X509Certificate2 ca = CreateEphemeralCa("CN=San Test CA", null, caKey))
      using (X509Certificate2 leaf = CreateLeaf(ca, caKey, "MyHost", IPAddress.Loopback)) {

        HashSet<string> names = (HashSet<string>)InvokePrivate("ReadSubjectAlternativeNames", leaf);

        Assert.IsTrue(names.SetEquals(new string[] { "dns:myhost", "ip:127.0.0.1" }), string.Join(", ", names));
      }

    }

    #endregion

    #region " Helpers "

    /// <summary>
    /// Builds an in-memory configuration.
    /// </summary>
    private static IConfiguration BuildConfiguration(Dictionary<string, string> settings) {

      if (settings == null) {
        settings = new Dictionary<string, string>();
      }

      return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    /// <summary>
    /// Invokes the private 'EvaluateSubjectAlternativeNames'.
    /// </summary>
    private static void EvaluateNames(SelfHostingCertificateSettings settings, out string[] hostNames, out IPAddress[] ipAddresses) {

      MethodInfo method = typeof(SelfHostingCertificateGenerator).GetMethod("EvaluateSubjectAlternativeNames", _PrivateStatic);
      Assert.IsNotNull(method, "EvaluateSubjectAlternativeNames not found");

      object[] parameters = new object[] { settings, null, null };
      method.Invoke(null, parameters);

      hostNames = (string[])parameters[1];
      ipAddresses = (IPAddress[])parameters[2];
    }

    /// <summary>
    /// Invokes the private 'BuildNameConstraintsExtension'.
    /// </summary>
    private static X509Extension BuildNameConstraints(string[] hostNames, IPAddress[] ipAddresses) {
      return (X509Extension)InvokePrivate("BuildNameConstraintsExtension", hostNames, ipAddresses);
    }

    /// <summary>
    /// Invokes a private static helper of the SelfHostingCertificateGenerator by name.
    /// </summary>
    private static object InvokePrivate(string methodName, params object[] parameters) {

      MethodInfo method = typeof(SelfHostingCertificateGenerator).GetMethod(methodName, _PrivateStatic);
      Assert.IsNotNull(method, methodName + " not found");

      return method.Invoke(null, parameters);
    }

    /// <summary>
    /// Creates a self-signed in-memory CA with an own (disposed) key.
    /// </summary>
    private static X509Certificate2 CreateEphemeralCa(string subject, X509Extension nameConstraints) {

      using (RSA caKey = RSA.Create(2048)) {
        return CreateEphemeralCa(subject, nameConstraints, caKey);
      }

    }

    /// <summary>
    /// Creates a self-signed in-memory CA (same extensions as the generator) with the given key.
    /// </summary>
    private static X509Certificate2 CreateEphemeralCa(string subject, X509Extension nameConstraints, RSA caKey) {

      CertificateRequest request = new CertificateRequest(subject, caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

      request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
      request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
      request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));

      if (nameConstraints != null) {
        request.CertificateExtensions.Add(nameConstraints);
      }

      DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddDays(-1);

      return request.CreateSelfSigned(notBefore, notBefore.AddYears(1));
    }

    /// <summary>
    /// Creates an in-memory server certificate (same extensions as the generator) signed by the given CA.
    /// </summary>
    private static X509Certificate2 CreateLeaf(X509Certificate2 ca, RSA caKey, string dnsName, params IPAddress[] ipAddresses) {

      SubjectAlternativeNameBuilder sanBuilder = new SubjectAlternativeNameBuilder();
      sanBuilder.AddDnsName(dnsName);

      foreach (IPAddress ipAddress in ipAddresses) {
        sanBuilder.AddIpAddress(ipAddress);
      }

      using (RSA leafKey = RSA.Create(2048)) {

        CertificateRequest request = new CertificateRequest("CN=" + dnsName, leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        request.CertificateExtensions.Add(sanBuilder.Build(false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));

        X509SignatureGenerator signatureGenerator = X509SignatureGenerator.CreateForRSA(caKey, RSASignaturePadding.Pkcs1);
        byte[] serialNumber = RandomNumberGenerator.GetBytes(16);
        serialNumber[0] = (byte)(serialNumber[0] & 0x7F);

        return request.Create(ca.SubjectName, signatureGenerator, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(30), serialNumber);
      }

    }

    /// <summary>
    /// Validates the leaf against the given CA as only trusted root (no store access, no revocation check).
    /// </summary>
    private static bool BuildChain(X509Certificate2 leaf, X509Certificate2 ca, out X509ChainStatusFlags flags) {

      using (X509Chain chain = new X509Chain()) {

        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

        bool valid = chain.Build(leaf);

        flags = X509ChainStatusFlags.NoError;

        foreach (X509ChainStatus status in chain.ChainStatus) {
          flags = flags | status.Status;
        }

        return valid;
      }

    }

    #endregion

  }

}
