using Logging.SmartStandards;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Microsoft.AspNetCore.ClientGuard {

  /// <summary>
  /// Inclusive address range of one address family. Single addresses, wildcards, ranges and CIDR networks
  /// are all represented as ranges.
  /// </summary>
  internal sealed class ClientAddressRange {

    private readonly byte[] _LowerBound;

    private readonly byte[] _UpperBound;

    private readonly AddressFamily _AddressFamily;

    /// <summary>
    /// Creates an inclusive range between two addresses of the same address family.
    /// </summary>
    public ClientAddressRange(IPAddress lowerBound, IPAddress upperBound) {

      IPAddress normalizedLowerBound = ClientAddressMatcher.Normalize(lowerBound);
      IPAddress normalizedUpperBound = ClientAddressMatcher.Normalize(upperBound);

      if (normalizedLowerBound.AddressFamily != normalizedUpperBound.AddressFamily) {
        throw new FormatException($"The range '{lowerBound}-{upperBound}' mixes IPv4 and IPv6 addresses.");
      }

      _LowerBound = normalizedLowerBound.GetAddressBytes();
      _UpperBound = normalizedUpperBound.GetAddressBytes();
      _AddressFamily = normalizedLowerBound.AddressFamily;

      if (CompareBytes(_LowerBound, _UpperBound) > 0) {
        throw new FormatException($"The range '{lowerBound}-{upperBound}' has a lower bound greater than its upper bound.");
      }

    }

    /// <summary>
    /// Creates the range covered by a CIDR network (e.g. '192.168.4.0/24').
    /// </summary>
    public static ClientAddressRange FromCidr(IPAddress network, int prefixLength) {

      IPAddress normalizedNetwork = ClientAddressMatcher.Normalize(network);
      byte[] networkBytes = normalizedNetwork.GetAddressBytes();
      int totalBits = networkBytes.Length * 8;

      if (prefixLength < 0 || prefixLength > totalBits) {
        throw new FormatException($"The prefix length '/{prefixLength}' is invalid for '{network}'.");
      }

      byte[] lowerBytes = new byte[networkBytes.Length];
      byte[] upperBytes = new byte[networkBytes.Length];

      for (int byteIndex = 0; byteIndex < networkBytes.Length; byteIndex++) {

        int networkBitsInThisByte = prefixLength - (byteIndex * 8);
        byte mask;

        if (networkBitsInThisByte >= 8) {
          mask = 0xFF;
        }
        else if (networkBitsInThisByte <= 0) {
          mask = 0x00;
        }
        else {
          mask = (byte)(0xFF << (8 - networkBitsInThisByte));
        }

        lowerBytes[byteIndex] = (byte)(networkBytes[byteIndex] & mask);
        upperBytes[byteIndex] = (byte)(networkBytes[byteIndex] | (byte)~mask);
      }

      return new ClientAddressRange(new IPAddress(lowerBytes), new IPAddress(upperBytes));
    }

    /// <summary>
    /// Returns true, if the given (already normalized) address lies within this range.
    /// </summary>
    public bool Contains(IPAddress normalizedAddress) {

      if (normalizedAddress.AddressFamily != _AddressFamily) {
        return false;
      }

      byte[] addressBytes = normalizedAddress.GetAddressBytes();

      return (CompareBytes(addressBytes, _LowerBound) >= 0 && CompareBytes(addressBytes, _UpperBound) <= 0);
    }

    /// <summary>
    /// Returns a readable representation (for logging).
    /// </summary>
    public override string ToString() {

      IPAddress lowerBound = new IPAddress(_LowerBound);
      IPAddress upperBound = new IPAddress(_UpperBound);

      if (lowerBound.Equals(upperBound)) {
        return lowerBound.ToString();
      }

      return lowerBound.ToString() + "-" + upperBound.ToString();
    }

    /// <summary>
    /// Compares two address byte arrays of the same length (big endian).
    /// </summary>
    private static int CompareBytes(byte[] left, byte[] right) {

      for (int byteIndex = 0; byteIndex < left.Length; byteIndex++) {

        if (left[byteIndex] != right[byteIndex]) {
          return left[byteIndex].CompareTo(right[byteIndex]);
        }

      }

      return 0;
    }

  }

  /// <summary>
  /// Matches client addresses against a semicolon-separated list of entries
  /// ('*', single IPs, IPv4 wildcards, ranges, CIDR networks, DNS names, 'localhost' and '{HOSTNAME}').
  /// DNS names (and '{HOSTNAME}') are resolved periodically; all resulting addresses match.
  /// </summary>
  internal sealed class ClientAddressMatcher {

    private const string _HostNamePlaceholder = "{HOSTNAME}";

    private static readonly TimeSpan _DnsRefreshInterval = TimeSpan.FromSeconds(60);

    private readonly string _Expression;

    private readonly bool _MatchesAll;

    private readonly bool _MatchesLoopback;

    private readonly ClientAddressRange[] _StaticRanges;

    private readonly string[] _DnsNames;

    private readonly Func<string, IPAddress[]> _Resolver;

    private readonly Dictionary<string, IPAddress[]> _LastKnownResolutions = new Dictionary<string, IPAddress[]>(StringComparer.OrdinalIgnoreCase);

    private readonly object _RefreshSyncRoot = new object();

    private IPAddress[] _ResolvedAddresses = new IPAddress[0];

    private Timer _RefreshTimer = null;

    private ClientAddressMatcher(
      string expression, bool matchesAll, bool matchesLoopback,
      ClientAddressRange[] staticRanges, string[] dnsNames, Func<string, IPAddress[]> resolver
    ) {

      _Expression = expression;
      _MatchesAll = matchesAll;
      _MatchesLoopback = matchesLoopback;
      _StaticRanges = staticRanges;
      _DnsNames = dnsNames;
      _Resolver = resolver;

    }

    /// <summary>
    /// The original expression (for logging).
    /// </summary>
    public string Expression {
      get {
        return _Expression;
      }
    }

    /// <summary>
    /// True, if the expression contains '*'.
    /// </summary>
    public bool MatchesAll {
      get {
        return _MatchesAll;
      }
    }

    /// <summary>
    /// True, if the expression contains no entries at all.
    /// </summary>
    public bool IsEmpty {
      get {
        return (!_MatchesAll && !_MatchesLoopback && _StaticRanges.Length == 0 && _DnsNames.Length == 0);
      }
    }

    /// <summary>
    /// The DNS names which are resolved periodically ('{HOSTNAME}' is already replaced by the own host name).
    /// </summary>
    public string[] DnsNames {
      get {
        return _DnsNames;
      }
    }

    /// <summary>
    /// The addresses resulting from the last DNS resolution.
    /// </summary>
    public IPAddress[] ResolvedAddresses {
      get {
        return _ResolvedAddresses;
      }
    }

    /// <summary>
    /// Parses a semicolon-separated expression. Invalid entries throw a FormatException (fail fast).
    /// </summary>
    /// <param name="expression">The expression, e.g. 'localhost;{HOSTNAME};192.168.4.0/24'.</param>
    /// <param name="settingName">The name of the setting (for error messages).</param>
    /// <param name="allowMatchAll">False, if the entry '*' is not permitted for this setting.</param>
    /// <param name="resolver">Resolves DNS names to addresses (null = System.Net.Dns).</param>
    public static ClientAddressMatcher Parse(
      string expression, string settingName, bool allowMatchAll, Func<string, IPAddress[]> resolver
    ) {

      if (resolver == null) {
        resolver = Dns.GetHostAddresses;
      }

      if (expression == null) {
        expression = string.Empty;
      }

      bool matchesAll = false;
      bool matchesLoopback = false;
      List<ClientAddressRange> staticRanges = new List<ClientAddressRange>();
      List<string> dnsNames = new List<string>();

      string[] entries = expression.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

      foreach (string entry in entries) {

        if (entry == "*") {

          if (!allowMatchAll) {
            throw new FormatException($"The entry '*' is not permitted for setting '{settingName}'.");
          }

          matchesAll = true;
          continue;
        }

        if (string.Equals(entry, "localhost", StringComparison.OrdinalIgnoreCase)) {
          matchesLoopback = true;
          continue;
        }

        if (string.Equals(entry, _HostNamePlaceholder, StringComparison.OrdinalIgnoreCase)) {
          dnsNames.Add(Dns.GetHostName());
          continue;
        }

        if (TryParseAddressEntry(entry, settingName, out ClientAddressRange range)) {
          staticRanges.Add(range);
          continue;
        }

        if (Uri.CheckHostName(entry) == UriHostNameType.Dns) {
          dnsNames.Add(entry);
          continue;
        }

        throw new FormatException($"The entry '{entry}' of setting '{settingName}' is neither an IP address, range, wildcard, CIDR network nor a DNS name.");
      }

      return new ClientAddressMatcher(
        expression, matchesAll, matchesLoopback,
        staticRanges.ToArray(), dnsNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), resolver
      );
    }

    /// <summary>
    /// Maps IPv4-mapped IPv6 addresses ('::ffff:a.b.c.d') to IPv4, so that both notations match the same entries.
    /// </summary>
    public static IPAddress Normalize(IPAddress address) {

      if (address.IsIPv4MappedToIPv6) {
        return address.MapToIPv4();
      }

      return address;
    }

    /// <summary>
    /// Returns true, if the given address matches any entry.
    /// </summary>
    public bool IsMatch(IPAddress address) {

      if (_MatchesAll) {
        return true;
      }

      IPAddress normalizedAddress = Normalize(address);

      if (_MatchesLoopback && IPAddress.IsLoopback(normalizedAddress)) {
        return true;
      }

      foreach (ClientAddressRange range in _StaticRanges) {

        if (range.Contains(normalizedAddress)) {
          return true;
        }

      }

      IPAddress[] resolvedAddresses = _ResolvedAddresses;

      foreach (IPAddress resolvedAddress in resolvedAddresses) {

        if (resolvedAddress.Equals(normalizedAddress)) {
          return true;
        }

      }

      return false;
    }

    /// <summary>
    /// Resolves all DNS names once. On resolution failures the last known result of the affected name is kept.
    /// </summary>
    public void RefreshDnsEntries() {

      lock (_RefreshSyncRoot) {

        foreach (string dnsName in _DnsNames) {

          try {

            IPAddress[] addresses = _Resolver.Invoke(dnsName);

            if (addresses != null && addresses.Length > 0) {
              _LastKnownResolutions[dnsName] = addresses.Select((a) => Normalize(a)).ToArray();
            }

          }
          catch (SocketException ex) {
            DevLogger.LogError(ex);
          }

        }

        List<IPAddress> allAddresses = new List<IPAddress>();

        foreach (IPAddress[] addresses in _LastKnownResolutions.Values) {
          allAddresses.AddRange(addresses);
        }

        _ResolvedAddresses = allAddresses.Distinct().ToArray();
      }

    }

    /// <summary>
    /// Resolves the DNS names immediately and then every 60 seconds (no-op, if there are no DNS names).
    /// </summary>
    public void StartPeriodicDnsRefresh() {

      if (_DnsNames.Length == 0 || _RefreshTimer != null) {
        return;
      }

      this.RefreshDnsEntries();

      _RefreshTimer = new Timer(
        (state) => this.RefreshDnsEntries(), null, _DnsRefreshInterval, _DnsRefreshInterval
      );

    }

    /// <summary>
    /// Returns a readable summary of the effective entries (for logging).
    /// </summary>
    public string Describe() {

      if (_MatchesAll) {
        return "*";
      }

      List<string> parts = new List<string>();

      if (_MatchesLoopback) {
        parts.Add("localhost");
      }

      foreach (ClientAddressRange range in _StaticRanges) {
        parts.Add(range.ToString());
      }

      foreach (string dnsName in _DnsNames) {

        IPAddress[] addresses;

        if (_LastKnownResolutions.TryGetValue(dnsName, out addresses)) {
          parts.Add(dnsName + " (" + string.Join(", ", addresses.Select((a) => a.ToString())) + ")");
        }
        else {
          parts.Add(dnsName + " (unresolved)");
        }

      }

      return string.Join("; ", parts);
    }

    /// <summary>
    /// Parses a single IP address, an IPv4 wildcard ('192.168.4.*'), a range ('a-b') or a CIDR network ('a/n').
    /// Returns false for anything else (e.g. DNS names).
    /// </summary>
    private static bool TryParseAddressEntry(string entry, string settingName, out ClientAddressRange range) {

      range = null;

      int slashIndex = entry.IndexOf('/');

      if (slashIndex > 0) {

        string networkPart = entry.Substring(0, slashIndex);
        string prefixPart = entry.Substring(slashIndex + 1);

        if (!TryParseStrictAddress(networkPart, out IPAddress network) || !int.TryParse(prefixPart, out int prefixLength)) {
          throw new FormatException($"The entry '{entry}' of setting '{settingName}' is not a valid CIDR network.");
        }

        range = ClientAddressRange.FromCidr(network, prefixLength);
        return true;
      }

      if (entry.Contains('*')) {
        range = ParseIPv4Wildcard(entry, settingName);
        return true;
      }

      int dashIndex = entry.IndexOf('-');

      if (dashIndex > 0) {

        string lowerPart = entry.Substring(0, dashIndex).Trim();
        string upperPart = entry.Substring(dashIndex + 1).Trim();

        if (TryParseStrictAddress(lowerPart, out IPAddress lowerBound) && TryParseStrictAddress(upperPart, out IPAddress upperBound)) {
          range = new ClientAddressRange(lowerBound, upperBound);
          return true;
        }

        //could still be a DNS name containing a dash
        return false;
      }

      if (TryParseStrictAddress(entry, out IPAddress singleAddress)) {
        range = new ClientAddressRange(singleAddress, singleAddress);
        return true;
      }

      return false;
    }

    /// <summary>
    /// Parses an IPv4 wildcard like '192.168.4.*' or '10.*.*.*' into a range.
    /// </summary>
    private static ClientAddressRange ParseIPv4Wildcard(string entry, string settingName) {

      string[] octets = entry.Split('.');

      if (octets.Length != 4) {
        throw new FormatException($"The wildcard entry '{entry}' of setting '{settingName}' must have four octets.");
      }

      byte[] lowerBytes = new byte[4];
      byte[] upperBytes = new byte[4];

      for (int octetIndex = 0; octetIndex < 4; octetIndex++) {

        string octet = octets[octetIndex].Trim();

        if (octet == "*") {
          lowerBytes[octetIndex] = 0;
          upperBytes[octetIndex] = 255;
        }
        else if (byte.TryParse(octet, out byte octetValue)) {
          lowerBytes[octetIndex] = octetValue;
          upperBytes[octetIndex] = octetValue;
        }
        else {
          throw new FormatException($"The wildcard entry '{entry}' of setting '{settingName}' contains the invalid octet '{octet}'.");
        }

      }

      return new ClientAddressRange(new IPAddress(lowerBytes), new IPAddress(upperBytes));
    }

    /// <summary>
    /// Parses an IP address, but only in its complete notation (IPv4 with four octets or IPv6 with colons),
    /// because 'IPAddress.TryParse' would also accept abbreviated forms like '10' (= 0.0.0.10).
    /// </summary>
    internal static bool TryParseStrictAddress(string value, out IPAddress address) {

      address = null;

      if (string.IsNullOrWhiteSpace(value)) {
        return false;
      }

      string trimmedValue = value.Trim();
      bool looksLikeIPv6 = trimmedValue.Contains(':');
      bool looksLikeIPv4 = (trimmedValue.Count((c) => c == '.') == 3 && trimmedValue.All((c) => char.IsDigit(c) || c == '.'));

      if (!looksLikeIPv6 && !looksLikeIPv4) {
        return false;
      }

      return IPAddress.TryParse(trimmedValue, out address);
    }

  }

}
