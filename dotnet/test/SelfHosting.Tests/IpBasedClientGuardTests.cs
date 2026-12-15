using Microsoft.AspNetCore.ClientGuard;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Net;

namespace TemplateNamespace.Tests {

  [TestClass]
  public class IpBasedClientGuardTests {

    private static readonly long _StartTicks = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).Ticks;

    private long _NowTicks = _StartTicks;

    #region " Helpers "

    private static IPAddress[] ResolveNothing(string dnsName) {

      return new IPAddress[0];
    }

    private static ClientGuardSettings ParseSettings(Dictionary<string, string> values, Func<string, IPAddress[]> resolver) {

      if (resolver == null) {
        resolver = ResolveNothing;
      }

      return ClientGuardSettings.Parse(
        (settingName) => {

          string value;

          if (values.TryGetValue(settingName, out value)) {
            return value;
          }

          return null;
        },
        resolver
      );
    }

    private ClientGuardEngine CreateEngine(Dictionary<string, string> values) {

      ClientGuardSettings settings = ParseSettings(values, null);

      return new ClientGuardEngine(settings, () => _NowTicks);
    }

    private void AdvanceMilliseconds(int milliseconds) {

      _NowTicks += TimeSpan.FromMilliseconds(milliseconds).Ticks;

    }

    private static ClientAddressMatcher ParseMatcher(string expression) {

      return ClientAddressMatcher.Parse(expression, "AllowedClients", true, ResolveNothing);
    }

    #endregion

    #region " Address matching "

    [TestMethod]
    public void Matcher_SingleAddressesAndWildcards_MatchExpectedAddresses() {

      ClientAddressMatcher matcher = ParseMatcher("10.0.0.5;192.168.4.*;::2");

      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("10.0.0.5")));
      Assert.IsFalse(matcher.IsMatch(IPAddress.Parse("10.0.0.6")));
      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("192.168.4.200")));
      Assert.IsFalse(matcher.IsMatch(IPAddress.Parse("192.168.5.1")));
      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("::2")));

    }

    [TestMethod]
    public void Matcher_RangesAndCidr_MatchInclusiveBounds() {

      ClientAddressMatcher matcher = ParseMatcher("10.0.100.0-10.0.100.34;172.16.0.0/12;fd00::/8");

      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("10.0.100.0")));
      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("10.0.100.34")));
      Assert.IsFalse(matcher.IsMatch(IPAddress.Parse("10.0.100.35")));
      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("172.31.255.255")));
      Assert.IsFalse(matcher.IsMatch(IPAddress.Parse("172.32.0.0")));
      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("fd12::1")));
      Assert.IsFalse(matcher.IsMatch(IPAddress.Parse("fe80::1")));

    }

    [TestMethod]
    public void Matcher_IPv4MappedIPv6_IsNormalized() {

      ClientAddressMatcher matcher = ParseMatcher("192.168.4.0/24");

      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("::ffff:192.168.4.7")));

    }

    [TestMethod]
    public void Matcher_Localhost_MatchesLoopbackOnly() {

      ClientAddressMatcher matcher = ParseMatcher("localhost");

      Assert.IsTrue(matcher.IsMatch(IPAddress.Loopback));
      Assert.IsTrue(matcher.IsMatch(IPAddress.IPv6Loopback));
      Assert.IsFalse(matcher.IsMatch(IPAddress.Parse("10.0.0.1")));

    }

    [TestMethod]
    public void Matcher_Star_MatchesEverybody() {

      ClientAddressMatcher matcher = ParseMatcher("*");

      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("8.8.8.8")));

    }

    [TestMethod]
    public void Matcher_DnsNames_AreResolvedAndKeepLastKnownGoodOnFailure() {

      bool failResolution = false;

      Func<string, IPAddress[]> resolver = (dnsName) => {

        if (failResolution) {
          throw new System.Net.Sockets.SocketException();
        }

        if (dnsName == "host.example.org") {
          return new IPAddress[] { IPAddress.Parse("10.1.1.1") };
        }

        return new IPAddress[0];
      };

      ClientAddressMatcher matcher = ClientAddressMatcher.Parse("host.example.org", "AllowedClients", true, resolver);

      Assert.IsFalse(matcher.IsMatch(IPAddress.Parse("10.1.1.1")));

      matcher.RefreshDnsEntries();
      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("10.1.1.1")));

      failResolution = true;
      matcher.RefreshDnsEntries();
      Assert.IsTrue(matcher.IsMatch(IPAddress.Parse("10.1.1.1")));

    }

    [TestMethod]
    public void Matcher_HostNamePlaceholder_IsReplacedByOwnHostName() {

      ClientAddressMatcher matcher = ParseMatcher("{HOSTNAME}");

      CollectionAssert.Contains(matcher.DnsNames, Dns.GetHostName());

    }

    [TestMethod]
    public void Matcher_InvalidEntries_ThrowFormatException() {

      Assert.ThrowsExactly<FormatException>(() => ParseMatcher("10.0.0.0/33"));
      Assert.ThrowsExactly<FormatException>(() => ParseMatcher("192.168.*"));
      Assert.ThrowsExactly<FormatException>(() => ParseMatcher("10.0.0.9-10.0.0.1"));
      Assert.ThrowsExactly<FormatException>(() => ParseMatcher("not a host!"));
      Assert.ThrowsExactly<FormatException>(() => ClientAddressMatcher.Parse("*", "ClientForwardedHeaderTrustedProxies", false, ResolveNothing));

    }

    #endregion

    #region " Settings "

    [TestMethod]
    public void Settings_Missing_MeanOpenAndUnlimited() {

      ClientGuardSettings settings = ParseSettings(new Dictionary<string, string>(), null);

      Assert.IsTrue(settings.AllowedClients.MatchesAll);
      Assert.IsTrue(settings.PerIpCallLimit.IsUnlimited);
      Assert.IsTrue(settings.AlloverCallLimit.IsUnlimited);
      Assert.IsFalse(settings.IsDelayStageEnabled);
      Assert.IsTrue(settings.TrustedProxies.IsEmpty);
      Assert.IsTrue(settings.IsInactive);

    }

    [TestMethod]
    public void Settings_RecommendedTemplateValues_AreParsed() {

      ClientGuardSettings settings = ParseSettings(
        new Dictionary<string, string> {
          { "AllowedClients", "localhost;10.0.0.0/8" },
          { "ClientPerIpCallLimit", "20/600/20000" },
          { "ClientAlloverCallLimit", "200/6000/200000" },
          { "ClientThrottleDelay", "1000/4/100" }
        },
        null
      );

      Assert.AreEqual(20L, settings.PerIpCallLimit.PerSecond);
      Assert.AreEqual(600L, settings.PerIpCallLimit.PerMinute);
      Assert.AreEqual(20000L, settings.PerIpCallLimit.PerHour);
      Assert.AreEqual(200000L, settings.AlloverCallLimit.PerHour);
      Assert.AreEqual(1000, settings.MaxDelayMs);
      Assert.AreEqual(4, settings.MaxWaitingPerIp);
      Assert.AreEqual(100, settings.MaxWaitingOverall);
      Assert.IsTrue(settings.IsDelayStageEnabled);
      Assert.IsFalse(settings.IsInactive);

    }

    [TestMethod]
    public void Settings_InvalidLimitSyntax_ThrowsFormatException() {

      Assert.ThrowsExactly<FormatException>(
        () => ParseSettings(new Dictionary<string, string> { { "ClientPerIpCallLimit", "20/600" } }, null)
      );

      Assert.ThrowsExactly<FormatException>(
        () => ParseSettings(new Dictionary<string, string> { { "ClientAlloverCallLimit", "a/b/c" } }, null)
      );

      Assert.ThrowsExactly<FormatException>(
        () => ParseSettings(new Dictionary<string, string> { { "ClientThrottleDelay", "1000/-1/100" } }, null)
      );

    }

    #endregion

    #region " Sliding windows "

    [TestMethod]
    public void SlidingWindow_EventsExpireAfterWindow() {

      SlidingWindowCounter counter = new SlidingWindowCounter(TimeSpan.FromSeconds(1), 10);

      counter.Increment(_StartTicks);
      counter.Increment(_StartTicks);

      Assert.AreEqual(2L, counter.GetCount(_StartTicks));
      Assert.AreEqual(2L, counter.GetCount(_StartTicks + TimeSpan.FromMilliseconds(900).Ticks));
      Assert.AreEqual(0L, counter.GetCount(_StartTicks + TimeSpan.FromMilliseconds(1000).Ticks));

    }

    [TestMethod]
    public void SlidingWindow_NoDoubleBurstAtWindowBoundary() {

      SlidingWindowCounter counter = new SlidingWindowCounter(TimeSpan.FromSeconds(1), 10);
      long lateInFirstSecond = _StartTicks + TimeSpan.FromMilliseconds(950).Ticks;
      long earlyInNextSecond = _StartTicks + TimeSpan.FromMilliseconds(1050).Ticks;

      for (int index = 0; index < 5; index++) {
        counter.Increment(lateInFirstSecond);
      }

      Assert.AreEqual(5L, counter.GetCount(earlyInNextSecond));

    }

    [TestMethod]
    public void SlidingWindow_TicksUntilBelow_PointsToOldestBucketExpiry() {

      SlidingWindowCounter counter = new SlidingWindowCounter(TimeSpan.FromSeconds(1), 10);

      counter.Increment(_StartTicks);
      counter.Increment(_StartTicks + TimeSpan.FromMilliseconds(500).Ticks);

      long nowTicks = _StartTicks + TimeSpan.FromMilliseconds(600).Ticks;
      long ticksUntilBelow = counter.GetTicksUntilBelow(2, nowTicks);

      Assert.AreEqual(TimeSpan.FromMilliseconds(400).Ticks, ticksUntilBelow);
      Assert.AreEqual(0L, counter.GetTicksUntilBelow(3, nowTicks));

    }

    #endregion

    #region " Engine "

    [TestMethod]
    public void Engine_NotAllowedClient_IsRejected() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string> { { "AllowedClients", "10.0.0.0/8" } });

      Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(IPAddress.Parse("10.2.3.4"), true).Verdict);
      Assert.AreEqual(ClientGuardVerdict.NotAllowed, engine.Evaluate(IPAddress.Parse("192.168.1.1"), true).Verdict);

    }

    [TestMethod]
    public void Engine_Loopback_IsAlwaysAllowedAndBypassesPerIpLimit() {

      ClientGuardEngine engine = this.CreateEngine(
        new Dictionary<string, string> { { "AllowedClients", "10.0.0.1" }, { "ClientPerIpCallLimit", "1/0/0" } }
      );

      for (int index = 0; index < 5; index++) {
        Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(IPAddress.Loopback, true).Verdict);
      }

    }

    [TestMethod]
    public void Engine_PerIpLimit_RejectsWith429DataAndRecovers() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string> { { "ClientPerIpCallLimit", "2/0/0" } });
      IPAddress client = IPAddress.Parse("10.0.0.1");

      Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(client, true).Verdict);
      Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(client, true).Verdict);

      ClientGuardDecision decision = engine.Evaluate(client, true);

      Assert.AreEqual(ClientGuardVerdict.PerIpLimitReached, decision.Verdict);
      Assert.AreEqual(ClientGuardWindow.Second, decision.Window);
      Assert.AreEqual(1, decision.RetryAfterSeconds);

      Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(IPAddress.Parse("10.0.0.2"), true).Verdict);

      this.AdvanceMilliseconds(1000);
      Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(client, true).Verdict);

    }

    [TestMethod]
    public void Engine_PerIpLimit_ReportsHourBeforeMinuteBeforeSecond() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string> { { "ClientPerIpCallLimit", "2/2/2" } });
      IPAddress client = IPAddress.Parse("10.0.0.1");

      engine.Evaluate(client, true);
      engine.Evaluate(client, true);

      ClientGuardDecision decision = engine.Evaluate(client, true);

      Assert.AreEqual(ClientGuardWindow.Hour, decision.Window);
      Assert.IsTrue(decision.RetryAfterSeconds > 3000);

    }

    [TestMethod]
    public void Engine_DelayStage_OnlyForSecondWindowAndWithinCaps() {

      ClientGuardEngine engine = this.CreateEngine(
        new Dictionary<string, string> { { "ClientPerIpCallLimit", "1/0/0" }, { "ClientThrottleDelay", "1000/2/100" } }
      );

      IPAddress client = IPAddress.Parse("10.0.0.1");

      Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(client, true).Verdict);
      Assert.AreEqual(ClientGuardVerdict.Wait, engine.Evaluate(client, true).Verdict);
      Assert.AreEqual(ClientGuardVerdict.Wait, engine.Evaluate(client, true).Verdict);
      Assert.AreEqual(ClientGuardVerdict.PerIpLimitReached, engine.Evaluate(client, true).Verdict);

      engine.EndWaiting(client);

      Assert.AreEqual(ClientGuardVerdict.Wait, engine.Evaluate(client, true).Verdict);
      Assert.AreEqual(ClientGuardVerdict.PerIpLimitReached, engine.Evaluate(client, false).Verdict);

    }

    [TestMethod]
    public void Engine_DelayStage_NotUsedForMinuteWindow() {

      ClientGuardEngine engine = this.CreateEngine(
        new Dictionary<string, string> { { "ClientPerIpCallLimit", "0/1/0" }, { "ClientThrottleDelay", "1000/4/100" } }
      );

      IPAddress client = IPAddress.Parse("10.0.0.1");

      engine.Evaluate(client, true);

      Assert.AreEqual(ClientGuardVerdict.PerIpLimitReached, engine.Evaluate(client, true).Verdict);

    }

    [TestMethod]
    public void Engine_AlloverLimit_ThrottlesMostPersistentClientFirst() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string> { { "ClientAlloverCallLimit", "0/10/0" } });
      IPAddress heavyClient = IPAddress.Parse("10.0.0.1");
      IPAddress lightClient = IPAddress.Parse("10.0.0.2");

      Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(lightClient, true).Verdict);

      for (int index = 0; index < 9; index++) {
        Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(heavyClient, true).Verdict);
      }

      ClientGuardDecision heavyDecision = engine.Evaluate(heavyClient, true);

      Assert.AreEqual(ClientGuardVerdict.AlloverLimitReached, heavyDecision.Verdict);
      Assert.AreEqual(ClientGuardWindow.Minute, heavyDecision.Window);

      Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(lightClient, true).Verdict);

    }

    [TestMethod]
    public void Engine_AlloverLimit_HardCapAppliesToEverybody() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string> { { "ClientAlloverCallLimit", "0/4/0" } });

      for (int index = 0; index < 5; index++) {
        Assert.AreEqual(ClientGuardVerdict.Allowed, engine.Evaluate(IPAddress.Parse("10.0.0." + (index + 1).ToString()), true).Verdict);
      }

      Assert.AreEqual(ClientGuardVerdict.AlloverLimitReached, engine.Evaluate(IPAddress.Parse("10.0.0.99"), true).Verdict);

    }

    [TestMethod]
    public void Engine_LoopbackCountsTowardsAlloverLimit() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string> { { "ClientAlloverCallLimit", "2/0/0" } });

      engine.Evaluate(IPAddress.Loopback, true);
      engine.Evaluate(IPAddress.Loopback, true);

      Assert.AreEqual(ClientGuardVerdict.AlloverLimitReached, engine.Evaluate(IPAddress.Loopback, true).Verdict);

    }

    [TestMethod]
    public void Engine_IdleClients_AreExpired() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string> { { "ClientPerIpCallLimit", "10/0/0" } });

      engine.Evaluate(IPAddress.Parse("10.0.0.1"), true);
      Assert.AreEqual(1, engine.TrackedClientCount);

      _NowTicks += TimeSpan.FromHours(2).Ticks;
      engine.Evaluate(IPAddress.Parse("10.0.0.2"), true);

      Assert.AreEqual(1, engine.TrackedClientCount);

    }

    [TestMethod]
    public void Engine_RejectionLogging_IsLimitedToOncePerMinute() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string>());
      IPAddress client = IPAddress.Parse("10.0.0.1");

      Assert.IsTrue(engine.ShouldLogRejection(client, ClientGuardVerdict.NotAllowed));
      Assert.IsFalse(engine.ShouldLogRejection(client, ClientGuardVerdict.NotAllowed));
      Assert.IsTrue(engine.ShouldLogRejection(client, ClientGuardVerdict.PerIpLimitReached));

      this.AdvanceMilliseconds(61000);
      Assert.IsTrue(engine.ShouldLogRejection(client, ClientGuardVerdict.NotAllowed));

    }

    #endregion

    #region " Forwarded headers "

    [TestMethod]
    public void ForwardedFor_IsIgnoredWithoutTrustedProxies() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string>());

      IPAddress clientAddress = engine.ResolveClientAddress(IPAddress.Parse("10.0.0.1"), "8.8.8.8");

      Assert.AreEqual(IPAddress.Parse("10.0.0.1"), clientAddress);

    }

    [TestMethod]
    public void ForwardedFor_IsIgnoredFromUntrustedPeer() {

      ClientGuardEngine engine = this.CreateEngine(
        new Dictionary<string, string> { { "ClientForwardedHeaderTrustedProxies", "10.0.0.254" } }
      );

      IPAddress clientAddress = engine.ResolveClientAddress(IPAddress.Parse("10.0.0.1"), "8.8.8.8");

      Assert.AreEqual(IPAddress.Parse("10.0.0.1"), clientAddress);

    }

    [TestMethod]
    public void ForwardedFor_UsesRightMostUntrustedHopFromTrustedPeer() {

      ClientGuardEngine engine = this.CreateEngine(
        new Dictionary<string, string> { { "ClientForwardedHeaderTrustedProxies", "10.0.0.250-10.0.0.254" } }
      );

      IPAddress clientAddress = engine.ResolveClientAddress(
        IPAddress.Parse("10.0.0.254"), "1.1.1.1, 192.168.1.7:4711, 10.0.0.250"
      );

      Assert.AreEqual(IPAddress.Parse("192.168.1.7"), clientAddress);

    }

    [TestMethod]
    public void MissingRemoteAddress_IsTreatedAsLoopback() {

      ClientGuardEngine engine = this.CreateEngine(new Dictionary<string, string>());

      Assert.AreEqual(IPAddress.Loopback, engine.ResolveClientAddress(null, null));

    }

    #endregion

  }

}
