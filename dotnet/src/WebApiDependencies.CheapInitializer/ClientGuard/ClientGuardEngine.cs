using System;
using System.Collections.Generic;
using System.Net;

namespace Microsoft.AspNetCore.ClientGuard {

  /// <summary>
  /// The startup-parsed settings of the IpBasedClientGuard.
  /// </summary>
  internal sealed class ClientGuardSettings {

    public const string AllowedClientsSettingName = "AllowedClients";

    public const string PerIpCallLimitSettingName = "ClientPerIpCallLimit";

    public const string AlloverCallLimitSettingName = "ClientAlloverCallLimit";

    public const string ThrottleDelaySettingName = "ClientThrottleDelay";

    public const string TrustedProxiesSettingName = "ClientForwardedHeaderTrustedProxies";

    private ClientAddressMatcher _AllowedClients;

    private ClientAddressMatcher _TrustedProxies;

    private CallLimit _PerIpCallLimit = CallLimit.Unlimited;

    private CallLimit _AlloverCallLimit = CallLimit.Unlimited;

    private int _MaxDelayMs = 0;

    private int _MaxWaitingPerIp = 0;

    private int _MaxWaitingOverall = 0;

    public ClientAddressMatcher AllowedClients {
      get {
        return _AllowedClients;
      }
    }

    public ClientAddressMatcher TrustedProxies {
      get {
        return _TrustedProxies;
      }
    }

    public CallLimit PerIpCallLimit {
      get {
        return _PerIpCallLimit;
      }
    }

    public CallLimit AlloverCallLimit {
      get {
        return _AlloverCallLimit;
      }
    }

    public int MaxDelayMs {
      get {
        return _MaxDelayMs;
      }
    }

    public int MaxWaitingPerIp {
      get {
        return _MaxWaitingPerIp;
      }
    }

    public int MaxWaitingOverall {
      get {
        return _MaxWaitingOverall;
      }
    }

    /// <summary>
    /// True, if the delay stage is enabled.
    /// </summary>
    public bool IsDelayStageEnabled {
      get {
        return (_MaxDelayMs > 0 && _MaxWaitingPerIp > 0 && _MaxWaitingOverall > 0);
      }
    }

    /// <summary>
    /// True, if the settings do not restrict anything (everybody allowed, no limits).
    /// </summary>
    public bool IsInactive {
      get {
        return (_AllowedClients.MatchesAll && _PerIpCallLimit.IsUnlimited && _AlloverCallLimit.IsUnlimited);
      }
    }

    /// <summary>
    /// Parses all settings. Missing values mean 'open / unlimited'; invalid values throw a FormatException (fail fast).
    /// </summary>
    /// <param name="getSettingValue">Returns the raw value of a setting by its name (or null, if missing).</param>
    /// <param name="resolver">Resolves DNS names to addresses (null = System.Net.Dns).</param>
    public static ClientGuardSettings Parse(Func<string, string> getSettingValue, Func<string, IPAddress[]> resolver) {

      ClientGuardSettings settings = new ClientGuardSettings();

      string allowedClients = getSettingValue.Invoke(AllowedClientsSettingName);

      if (string.IsNullOrWhiteSpace(allowedClients)) {
        allowedClients = "*";
      }

      settings._AllowedClients = ClientAddressMatcher.Parse(allowedClients, AllowedClientsSettingName, true, resolver);

      if (settings._AllowedClients.IsEmpty) {
        throw new FormatException($"The setting '{AllowedClientsSettingName}' contains no valid entry (use '*' to allow everybody).");
      }

      settings._TrustedProxies = ClientAddressMatcher.Parse(
        getSettingValue.Invoke(TrustedProxiesSettingName), TrustedProxiesSettingName, false, resolver
      );

      settings._PerIpCallLimit = CallLimit.Parse(getSettingValue.Invoke(PerIpCallLimitSettingName), PerIpCallLimitSettingName);
      settings._AlloverCallLimit = CallLimit.Parse(getSettingValue.Invoke(AlloverCallLimitSettingName), AlloverCallLimitSettingName);

      string throttleDelay = getSettingValue.Invoke(ThrottleDelaySettingName);

      if (!string.IsNullOrWhiteSpace(throttleDelay)) {

        long[] segments = CallLimit.ParseSegments(throttleDelay, ThrottleDelaySettingName, "maxDelayMs/maxWaitingPerIp/maxWaitingOverall");

        settings._MaxDelayMs = (int)Math.Min(segments[0], 60000);
        settings._MaxWaitingPerIp = (int)Math.Min(segments[1], int.MaxValue);
        settings._MaxWaitingOverall = (int)Math.Min(segments[2], int.MaxValue);
      }

      return settings;
    }

    /// <summary>
    /// Returns a readable summary of the effective settings (for logging).
    /// </summary>
    public string Describe() {

      string delay = "off";

      if (this.IsDelayStageEnabled) {
        delay = $"{_MaxDelayMs}ms/{_MaxWaitingPerIp}/{_MaxWaitingOverall}";
      }

      string trustedProxies = "none (forwarded headers ignored)";

      if (!_TrustedProxies.IsEmpty) {
        trustedProxies = _TrustedProxies.Describe();
      }

      return (
        $"{AllowedClientsSettingName}='{_AllowedClients.Describe()}' (+ implicit localhost), " +
        $"{PerIpCallLimitSettingName}='{_PerIpCallLimit}', " +
        $"{AlloverCallLimitSettingName}='{_AlloverCallLimit}', " +
        $"{ThrottleDelaySettingName}='{delay}', " +
        $"{TrustedProxiesSettingName}='{trustedProxies}'"
      );
    }

  }

  /// <summary>
  /// The kind of a guard decision.
  /// </summary>
  internal enum ClientGuardVerdict {
    Allowed = 0,
    Wait = 1,
    NotAllowed = 2,
    PerIpLimitReached = 3,
    AlloverLimitReached = 4
  }

  /// <summary>
  /// The result of a guard evaluation.
  /// </summary>
  internal sealed class ClientGuardDecision {

    private readonly ClientGuardVerdict _Verdict;

    private readonly ClientGuardWindow _Window;

    private readonly long _Ticks;

    public ClientGuardDecision(ClientGuardVerdict verdict, ClientGuardWindow window, long ticks) {

      _Verdict = verdict;
      _Window = window;
      _Ticks = ticks;

    }

    public ClientGuardVerdict Verdict {
      get {
        return _Verdict;
      }
    }

    /// <summary>
    /// The violated window (for limit verdicts).
    /// </summary>
    public ClientGuardWindow Window {
      get {
        return _Window;
      }
    }

    /// <summary>
    /// For 'Wait': the ticks to wait; for limit verdicts: the ticks until the violated window frees a slot.
    /// </summary>
    public long Ticks {
      get {
        return _Ticks;
      }
    }

    /// <summary>
    /// The value for the 'Retry-After' header (whole seconds, at least 1).
    /// </summary>
    public int RetryAfterSeconds {
      get {

        double seconds = Math.Ceiling(TimeSpan.FromTicks(_Ticks).TotalSeconds);

        if (seconds < 1) {
          return 1;
        }

        return (int)seconds;
      }
    }

  }

  /// <summary>
  /// The technology-independent core of the IpBasedClientGuard: address resolution, allow-list check,
  /// sliding-window limits and delay-stage bookkeeping. All state is guarded by one lock and bounded by expiry.
  /// </summary>
  internal sealed class ClientGuardEngine {

    /// <summary>
    /// Clients below their fair share may exceed a reached overall limit up to this factor
    /// (so that the most persistent callers are throttled first).
    /// </summary>
    private const double _AlloverHardCapFactor = 1.25;

    private static readonly long _ExpiryTicks = TimeSpan.FromHours(1).Ticks;

    private static readonly long _CleanupIntervalTicks = TimeSpan.FromMinutes(1).Ticks;

    private static readonly long _LogSuppressionTicks = TimeSpan.FromMinutes(1).Ticks;

    private readonly ClientGuardSettings _Settings;

    private readonly Func<long> _GetNowTicks;

    private readonly object _SyncRoot = new object();

    private readonly Dictionary<IPAddress, ClientCallCounters> _PerIpCounters = new Dictionary<IPAddress, ClientCallCounters>();

    private readonly ClientCallCounters _AlloverCounters = new ClientCallCounters();

    private readonly Dictionary<string, long> _LastLogTicksPerKey = new Dictionary<string, long>();

    private long _LastCleanupTicks = 0;

    /// <summary>
    /// Creates the engine.
    /// </summary>
    /// <param name="settings">The startup-parsed settings.</param>
    /// <param name="getNowTicks">Returns the current time in UTC ticks (null = DateTime.UtcNow).</param>
    public ClientGuardEngine(ClientGuardSettings settings, Func<long> getNowTicks) {

      if (getNowTicks == null) {
        getNowTicks = () => DateTime.UtcNow.Ticks;
      }

      _Settings = settings;
      _GetNowTicks = getNowTicks;

    }

    public ClientGuardSettings Settings {
      get {
        return _Settings;
      }
    }

    /// <summary>
    /// The number of tracked client addresses (for tests and diagnostics).
    /// </summary>
    public int TrackedClientCount {
      get {
        lock (_SyncRoot) {
          return _PerIpCounters.Count;
        }
      }
    }

    /// <summary>
    /// Determines the effective client address. A missing peer address (in-memory hosting) is treated as loopback.
    /// Forwarded headers are only honored, if the direct peer matches the trusted proxies: then the right-most
    /// address of 'X-Forwarded-For' which is not itself a trusted proxy is used.
    /// </summary>
    public IPAddress ResolveClientAddress(IPAddress remoteAddress, string forwardedFor) {

      if (remoteAddress == null) {
        return IPAddress.Loopback;
      }

      IPAddress peerAddress = ClientAddressMatcher.Normalize(remoteAddress);

      if (_Settings.TrustedProxies.IsEmpty || string.IsNullOrWhiteSpace(forwardedFor)) {
        return peerAddress;
      }

      if (!_Settings.TrustedProxies.IsMatch(peerAddress)) {
        return peerAddress;
      }

      string[] hops = forwardedFor.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
      IPAddress clientAddress = peerAddress;

      for (int hopIndex = hops.Length - 1; hopIndex >= 0; hopIndex--) {

        IPAddress hopAddress;

        if (!TryParseForwardedHop(hops[hopIndex], out hopAddress)) {
          //an unparsable hop ends the trusted chain
          return clientAddress;
        }

        clientAddress = ClientAddressMatcher.Normalize(hopAddress);

        if (!_Settings.TrustedProxies.IsMatch(clientAddress)) {
          return clientAddress;
        }

      }

      return clientAddress;
    }

    /// <summary>
    /// Evaluates a request of the given client. An 'Allowed' decision has already been counted;
    /// a 'Wait' decision has already reserved a waiting slot, which must be released via 'EndWaiting'.
    /// </summary>
    /// <param name="clientAddress">The effective client address.</param>
    /// <param name="mayWait">False, if the delay stage must not be used (e.g. after a request already waited).</param>
    public ClientGuardDecision Evaluate(IPAddress clientAddress, bool mayWait) {

      IPAddress normalizedAddress = ClientAddressMatcher.Normalize(clientAddress);
      bool isLoopback = IPAddress.IsLoopback(normalizedAddress);

      if (!isLoopback && !_Settings.AllowedClients.IsMatch(normalizedAddress)) {
        return new ClientGuardDecision(ClientGuardVerdict.NotAllowed, ClientGuardWindow.None, 0);
      }

      lock (_SyncRoot) {

        long nowTicks = _GetNowTicks.Invoke();

        this.CleanupIfDue(nowTicks);

        ClientCallCounters clientCounters;

        if (!_PerIpCounters.TryGetValue(normalizedAddress, out clientCounters)) {
          clientCounters = new ClientCallCounters();
          _PerIpCounters[normalizedAddress] = clientCounters;
        }

        ClientGuardDecision limitDecision = null;

        if (!isLoopback) {

          ClientGuardWindow perIpWindow = clientCounters.FindReachedLimit(_Settings.PerIpCallLimit, nowTicks);

          if (perIpWindow != ClientGuardWindow.None) {
            long ticksUntilFree = clientCounters.GetTicksUntilBelow(perIpWindow, _Settings.PerIpCallLimit.GetLimit(perIpWindow), nowTicks);
            limitDecision = new ClientGuardDecision(ClientGuardVerdict.PerIpLimitReached, perIpWindow, ticksUntilFree);
          }

        }

        if (limitDecision == null) {
          limitDecision = this.EvaluateAlloverLimit(clientCounters, nowTicks);
        }

        if (limitDecision == null) {
          clientCounters.Increment(nowTicks);
          _AlloverCounters.Increment(nowTicks);
          return new ClientGuardDecision(ClientGuardVerdict.Allowed, ClientGuardWindow.None, 0);
        }

        if (mayWait && this.CanWait(limitDecision, clientCounters)) {
          clientCounters.WaitingCount++;
          _AlloverCounters.WaitingCount++;
          return new ClientGuardDecision(ClientGuardVerdict.Wait, limitDecision.Window, limitDecision.Ticks);
        }

        return limitDecision;
      }

    }

    /// <summary>
    /// Releases a waiting slot which was reserved by a 'Wait' decision.
    /// </summary>
    public void EndWaiting(IPAddress clientAddress) {

      IPAddress normalizedAddress = ClientAddressMatcher.Normalize(clientAddress);

      lock (_SyncRoot) {

        ClientCallCounters clientCounters;

        if (_PerIpCounters.TryGetValue(normalizedAddress, out clientCounters) && clientCounters.WaitingCount > 0) {
          clientCounters.WaitingCount--;
        }

        if (_AlloverCounters.WaitingCount > 0) {
          _AlloverCounters.WaitingCount--;
        }

      }

    }

    /// <summary>
    /// Returns true at most once per minute for the given client address and verdict (log flood protection).
    /// </summary>
    public bool ShouldLogRejection(IPAddress clientAddress, ClientGuardVerdict verdict) {

      string key = clientAddress.ToString() + "|" + verdict.ToString();

      lock (_SyncRoot) {

        long nowTicks = _GetNowTicks.Invoke();
        long lastLogTicks;

        if (_LastLogTicksPerKey.TryGetValue(key, out lastLogTicks) && nowTicks - lastLogTicks < _LogSuppressionTicks) {
          return false;
        }

        _LastLogTicksPerKey[key] = nowTicks;
        return true;
      }

    }

    /// <summary>
    /// Checks the overall limit. If it is reached, only clients above their fair share are throttled
    /// (checked in the order hour, minute, second), until a hard cap is reached for everybody.
    /// </summary>
    private ClientGuardDecision EvaluateAlloverLimit(ClientCallCounters clientCounters, long nowTicks) {

      CallLimit alloverLimit = _Settings.AlloverCallLimit;
      ClientGuardWindow reachedWindow = _AlloverCounters.FindReachedLimit(alloverLimit, nowTicks);

      if (reachedWindow == ClientGuardWindow.None) {
        return null;
      }

      int activeClientCount = Math.Max(1, _PerIpCounters.Count);
      ClientGuardWindow[] windows = new ClientGuardWindow[] { ClientGuardWindow.Hour, ClientGuardWindow.Minute, ClientGuardWindow.Second };

      foreach (ClientGuardWindow window in windows) {

        long windowLimit = alloverLimit.GetLimit(window);

        if (windowLimit == 0) {
          continue;
        }

        long alloverCount = _AlloverCounters.GetCount(window, nowTicks);

        if (alloverCount < windowLimit) {
          continue;
        }

        double fairShare = (double)windowLimit / activeClientCount;
        bool isAboveFairShare = (clientCounters.GetCount(window, nowTicks) >= fairShare);
        bool isAboveHardCap = (alloverCount >= windowLimit * _AlloverHardCapFactor);

        if (isAboveFairShare || isAboveHardCap) {
          long ticksUntilFree = _AlloverCounters.GetTicksUntilBelow(window, windowLimit, nowTicks);
          return new ClientGuardDecision(ClientGuardVerdict.AlloverLimitReached, window, ticksUntilFree);
        }

      }

      return null;
    }

    /// <summary>
    /// The delay stage only absorbs the second window and respects the waiting caps.
    /// </summary>
    private bool CanWait(ClientGuardDecision limitDecision, ClientCallCounters clientCounters) {

      if (!_Settings.IsDelayStageEnabled || limitDecision.Window != ClientGuardWindow.Second) {
        return false;
      }

      if (limitDecision.Ticks > TimeSpan.FromMilliseconds(_Settings.MaxDelayMs).Ticks) {
        return false;
      }

      if (clientCounters.WaitingCount >= _Settings.MaxWaitingPerIp) {
        return false;
      }

      if (_AlloverCounters.WaitingCount >= _Settings.MaxWaitingOverall) {
        return false;
      }

      return true;
    }

    /// <summary>
    /// Removes expired client state (idle for more than one hour) once per minute.
    /// </summary>
    private void CleanupIfDue(long nowTicks) {

      if (nowTicks - _LastCleanupTicks < _CleanupIntervalTicks) {
        return;
      }

      _LastCleanupTicks = nowTicks;

      List<IPAddress> expiredAddresses = new List<IPAddress>();

      foreach (KeyValuePair<IPAddress, ClientCallCounters> entry in _PerIpCounters) {

        if (entry.Value.WaitingCount == 0 && nowTicks - entry.Value.LastActivityTicks > _ExpiryTicks) {
          expiredAddresses.Add(entry.Key);
        }

      }

      foreach (IPAddress expiredAddress in expiredAddresses) {
        _PerIpCounters.Remove(expiredAddress);
      }

      List<string> expiredLogKeys = new List<string>();

      foreach (KeyValuePair<string, long> entry in _LastLogTicksPerKey) {

        if (nowTicks - entry.Value > _LogSuppressionTicks) {
          expiredLogKeys.Add(entry.Key);
        }

      }

      foreach (string expiredLogKey in expiredLogKeys) {
        _LastLogTicksPerKey.Remove(expiredLogKey);
      }

    }

    /// <summary>
    /// Parses one 'X-Forwarded-For' hop, which may contain a port ('1.2.3.4:80', '[::1]:80').
    /// </summary>
    private static bool TryParseForwardedHop(string hop, out IPAddress address) {

      if (ClientAddressMatcher.TryParseStrictAddress(hop, out address)) {
        return true;
      }

      IPEndPoint endPoint;

      if (IPEndPoint.TryParse(hop, out endPoint) && ClientAddressMatcher.TryParseStrictAddress(endPoint.Address.ToString(), out address)) {
        return true;
      }

      address = null;
      return false;
    }

  }

}
