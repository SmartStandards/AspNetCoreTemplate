using System;

namespace Microsoft.AspNetCore.ClientGuard {

  /// <summary>
  /// The sliding windows used for call limits.
  /// </summary>
  internal enum ClientGuardWindow {
    None = 0,
    Second = 1,
    Minute = 2,
    Hour = 3
  }

  /// <summary>
  /// A call limit 'perSec/perMin/perHour'. A value of 0 means 'no limit for this window'.
  /// </summary>
  internal sealed class CallLimit {

    private readonly long _PerSecond;

    private readonly long _PerMinute;

    private readonly long _PerHour;

    /// <summary>
    /// Creates a call limit (0 = no limit for the respective window).
    /// </summary>
    public CallLimit(long perSecond, long perMinute, long perHour) {

      _PerSecond = perSecond;
      _PerMinute = perMinute;
      _PerHour = perHour;

    }

    /// <summary>
    /// A limit without any restriction.
    /// </summary>
    public static CallLimit Unlimited {
      get {
        return new CallLimit(0, 0, 0);
      }
    }

    public long PerSecond {
      get {
        return _PerSecond;
      }
    }

    public long PerMinute {
      get {
        return _PerMinute;
      }
    }

    public long PerHour {
      get {
        return _PerHour;
      }
    }

    /// <summary>
    /// True, if no window is limited.
    /// </summary>
    public bool IsUnlimited {
      get {
        return (_PerSecond == 0 && _PerMinute == 0 && _PerHour == 0);
      }
    }

    /// <summary>
    /// Returns the limit of the given window (0 = no limit).
    /// </summary>
    public long GetLimit(ClientGuardWindow window) {

      if (window == ClientGuardWindow.Second) {
        return _PerSecond;
      }

      if (window == ClientGuardWindow.Minute) {
        return _PerMinute;
      }

      if (window == ClientGuardWindow.Hour) {
        return _PerHour;
      }

      return 0;
    }

    /// <summary>
    /// Parses 'perSec/perMin/perHour'. A missing or empty value means 'unlimited'.
    /// Invalid syntax throws a FormatException (fail fast).
    /// </summary>
    public static CallLimit Parse(string value, string settingName) {

      if (string.IsNullOrWhiteSpace(value)) {
        return Unlimited;
      }

      long[] segments = ParseSegments(value, settingName, "perSec/perMin/perHour");

      return new CallLimit(segments[0], segments[1], segments[2]);
    }

    /// <summary>
    /// Parses exactly three non-negative integer segments separated by '/'.
    /// </summary>
    internal static long[] ParseSegments(string value, string settingName, string expectedSyntax) {

      string[] parts = value.Split('/', StringSplitOptions.TrimEntries);

      if (parts.Length != 3) {
        throw new FormatException($"The setting '{settingName}' must have the syntax '{expectedSyntax}' (found '{value}').");
      }

      long[] segments = new long[3];

      for (int index = 0; index < 3; index++) {

        if (!long.TryParse(parts[index], out long segment) || segment < 0) {
          throw new FormatException($"The setting '{settingName}' must have the syntax '{expectedSyntax}' with non-negative integers (found '{value}').");
        }

        segments[index] = segment;
      }

      return segments;
    }

    /// <summary>
    /// Returns a readable representation (for logging).
    /// </summary>
    public override string ToString() {

      if (this.IsUnlimited) {
        return "unlimited";
      }

      return _PerSecond.ToString() + "/" + _PerMinute.ToString() + "/" + _PerHour.ToString();
    }

  }

  /// <summary>
  /// Counts events within a sliding window using a fixed ring of buckets (bounded memory).
  /// The window slides with the granularity of one bucket.
  /// </summary>
  internal sealed class SlidingWindowCounter {

    private readonly long _BucketTicks;

    private readonly int _BucketCount;

    private readonly long[] _Counts;

    private readonly long[] _BucketNumbers;

    /// <summary>
    /// Creates a counter for the given window, divided into the given number of buckets.
    /// </summary>
    public SlidingWindowCounter(TimeSpan window, int bucketCount) {

      _BucketTicks = window.Ticks / bucketCount;
      _BucketCount = bucketCount;
      _Counts = new long[bucketCount];
      _BucketNumbers = new long[bucketCount];

      for (int index = 0; index < bucketCount; index++) {
        _BucketNumbers[index] = long.MinValue;
      }

    }

    /// <summary>
    /// Returns the number of events within the window ending at 'nowTicks'.
    /// </summary>
    public long GetCount(long nowTicks) {

      long currentBucketNumber = nowTicks / _BucketTicks;
      long count = 0;

      for (int index = 0; index < _BucketCount; index++) {

        if (this.IsWithinWindow(_BucketNumbers[index], currentBucketNumber)) {
          count += _Counts[index];
        }

      }

      return count;
    }

    /// <summary>
    /// Registers one event at 'nowTicks'.
    /// </summary>
    public void Increment(long nowTicks) {

      long currentBucketNumber = nowTicks / _BucketTicks;
      int slot = (int)(currentBucketNumber % _BucketCount);

      if (_BucketNumbers[slot] != currentBucketNumber) {
        _BucketNumbers[slot] = currentBucketNumber;
        _Counts[slot] = 0;
      }

      _Counts[slot]++;

    }

    /// <summary>
    /// Returns the ticks until the count within the window drops below 'limit' (0 if it already is below).
    /// </summary>
    public long GetTicksUntilBelow(long limit, long nowTicks) {

      long currentBucketNumber = nowTicks / _BucketTicks;
      long remainingCount = this.GetCount(nowTicks);

      if (remainingCount < limit) {
        return 0;
      }

      long oldestBucketNumber = currentBucketNumber - _BucketCount + 1;

      for (long bucketNumber = oldestBucketNumber; bucketNumber <= currentBucketNumber; bucketNumber++) {

        int slot = (int)(bucketNumber % _BucketCount);

        if (_BucketNumbers[slot] == bucketNumber) {
          remainingCount -= _Counts[slot];
        }

        if (remainingCount < limit) {
          long bucketLeavesWindowAtTicks = (bucketNumber + _BucketCount) * _BucketTicks;
          return bucketLeavesWindowAtTicks - nowTicks;
        }

      }

      //only reachable for a limit of 0 (which means 'unlimited' and is never evaluated)
      return _BucketCount * _BucketTicks;
    }

    /// <summary>
    /// True, if the bucket with the given number still belongs to the window.
    /// </summary>
    private bool IsWithinWindow(long bucketNumber, long currentBucketNumber) {

      return (bucketNumber > currentBucketNumber - _BucketCount && bucketNumber <= currentBucketNumber);
    }

  }

  /// <summary>
  /// The second, minute and hour counters of one client (or of all clients together).
  /// </summary>
  internal sealed class ClientCallCounters {

    private readonly SlidingWindowCounter _SecondCounter = new SlidingWindowCounter(TimeSpan.FromSeconds(1), 10);

    private readonly SlidingWindowCounter _MinuteCounter = new SlidingWindowCounter(TimeSpan.FromMinutes(1), 60);

    private readonly SlidingWindowCounter _HourCounter = new SlidingWindowCounter(TimeSpan.FromHours(1), 60);

    private long _LastActivityTicks = 0;

    private int _WaitingCount = 0;

    /// <summary>
    /// The time of the last registered call.
    /// </summary>
    public long LastActivityTicks {
      get {
        return _LastActivityTicks;
      }
    }

    /// <summary>
    /// The number of requests of this client which are currently waiting in the delay stage.
    /// </summary>
    public int WaitingCount {
      get {
        return _WaitingCount;
      }
      set {
        _WaitingCount = value;
      }
    }

    /// <summary>
    /// Registers one call in all windows.
    /// </summary>
    public void Increment(long nowTicks) {

      _SecondCounter.Increment(nowTicks);
      _MinuteCounter.Increment(nowTicks);
      _HourCounter.Increment(nowTicks);
      _LastActivityTicks = nowTicks;

    }

    /// <summary>
    /// Returns the number of calls within the given window.
    /// </summary>
    public long GetCount(ClientGuardWindow window, long nowTicks) {

      return this.GetCounter(window).GetCount(nowTicks);
    }

    /// <summary>
    /// Returns the ticks until the count of the given window drops below 'limit'.
    /// </summary>
    public long GetTicksUntilBelow(ClientGuardWindow window, long limit, long nowTicks) {

      return this.GetCounter(window).GetTicksUntilBelow(limit, nowTicks);
    }

    /// <summary>
    /// Returns the first window (checked in the order hour, minute, second) whose limit is reached.
    /// </summary>
    public ClientGuardWindow FindReachedLimit(CallLimit limit, long nowTicks) {

      ClientGuardWindow[] windows = new ClientGuardWindow[] { ClientGuardWindow.Hour, ClientGuardWindow.Minute, ClientGuardWindow.Second };

      foreach (ClientGuardWindow window in windows) {

        long windowLimit = limit.GetLimit(window);

        if (windowLimit > 0 && this.GetCount(window, nowTicks) >= windowLimit) {
          return window;
        }

      }

      return ClientGuardWindow.None;
    }

    private SlidingWindowCounter GetCounter(ClientGuardWindow window) {

      if (window == ClientGuardWindow.Second) {
        return _SecondCounter;
      }

      if (window == ClientGuardWindow.Minute) {
        return _MinuteCounter;
      }

      return _HourCounter;
    }

  }

}
