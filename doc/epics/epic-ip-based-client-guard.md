# Epic: IP-Based Client Guard (Allow-List and Call Limits)

Open: optional reputation/geo hooks. Dedicated documentation: [doc/ip-based-client-guard.md](../ip-based-client-guard.md).

Governing rules: this epic implements the technology-neutral skill `lightweight-http-transport-protection` (repository `AI-SKILLS-SMART`) for ASP.NET Core. Setting names, syntax, defaults, calibration and response semantics follow that skill; deviations must be decided explicitly and documented here.

## Motivation

ASP.NET Core offers `AllowedHosts` (filtering by the requested host header), but nothing out of the box that filters by the **calling client address**. Services built from this template are frequently operated in internal networks or on single machines and should be able to:

- hard-block callers that are not on an allow list,
- protect themselves against simple DoS / runaway clients by per-IP call limits,
- protect their overall capacity by a global call limit,

with nothing more than a few settings in `appsettings.json` and a single explicit registration call.

### Positioning

This is **not** a professional firewall, WAF or DDoS protection and must not be documented or sold as such. The goal is a small amount of out-of-the-box security - "better than nothing" - for:

- zero-trust thinking inside the own network (a service only answers the machines it is meant for),
- prototypes and small services that are reachable from the internet without a dedicated gateway,
- protection against accidental overload (runaway loops, misconfigured clients) rather than against determined attackers.

Volumetric attacks, spoofing at network level, distributed attacks and TLS-level abuse are explicitly out of scope; use a reverse proxy, gateway or firewall for those.

## Settings

All settings are optional top-level keys (next to `AllowedHosts`).

### `AllowedClients`

Semicolon-separated list of entries. Default when missing or empty: `"*"` (everybody allowed).

```json
"AllowedClients": "*"
"AllowedClients": "{HOSTNAME};192.168.4.*;10.0.100.0-10.0.100.34;"
"AllowedClients": "localhost;192.168.4.0/24;mydyndnsname.anydomain.org"
```

| Entry form | Example | Meaning |
| --- | --- | --- |
| `*` | `*` | Everybody allowed. |
| Single IP | `10.0.0.5`, `::1` | Exact match (IPv4 or IPv6). |
| Wildcard | `192.168.4.*` | Octet wildcard (IPv4). |
| Range | `10.0.100.0-10.0.100.34` | Inclusive range. |
| CIDR | `192.168.4.0/24` | Network prefix (IPv4 or IPv6). |
| DNS name | `mydyndnsname.anydomain.org` | Resolved every 60 seconds; **all** resulting IPs are allowed. |
| `localhost` | `localhost` | Loopback (`127.0.0.1` and `::1`). |
| `{HOSTNAME}` | `{HOSTNAME}` | Placeholder for the own machine; resolved every 60 seconds; all resulting IPs are allowed. |

### `ClientPerIpCallLimit`

Syntax: `"<maxCallsPerSecond>/<maxCallsPerMinute>/<maxCallsPerHour>"`, e.g. `"10/300/10000"`. Applies to each client IP separately. Missing = no limit.

Rejection: HTTP `429 Too Many Requests` with a clear reason ("rate limit reached") and `Retry-After`.

### `ClientAlloverCallLimit`

Syntax as above, e.g. `"100/3000/100000"`. Applies to the sum of all calls. Missing = no limit.

When exceeded, clients are throttled in this order:

1. clients exceeding their **hour** share,
2. then clients exceeding their **minute** share,
3. then clients exceeding their **second** share.

Rejection: HTTP `503 Service Unavailable` with a clear reason ("service is busy") and `Retry-After`.

### Time Windows (decided)

All limits are evaluated over **sliding** windows (last second / last minute / last hour), not fixed calendar windows. This avoids bursts at window boundaries (e.g. twice the limit around a full minute).

### `ClientThrottleDelay` - Delay Stage Before Rejection (decided)

Real throttling of noisy clients by **delaying the response** as a pre-stage before rejecting completely. Rationale: well-meaning synchronous clients (e.g. a loop calling the service as fast as it gets answers) are slowed down automatically and do not fail hard; only clients that keep exceeding the limits despite the delay get `429` / `503`.

Chosen variant "wait for a free slot": a request that would exceed a limit waits until the sliding window frees a slot again - but at most `maxDelayMs`. If a slot becomes free in time, the request is served; otherwise it is rejected. In practice this only takes effect for the second window (minute/hour slots free up too late and lead to direct rejection).

```json
"ClientThrottleDelay": "1000/4/100"
```

Syntax: `"<maxDelayMs>/<maxWaitingRequestsPerIp>/<maxWaitingRequestsOverall>"`. Missing or `0` = no delay stage (direct rejection). Calibration: see the helper documentation below.

Considerations:

- Delayed requests still occupy a connection; the number of concurrently waiting requests per client IP and overall is capped, otherwise the delay stage itself becomes a DoS amplifier. Above the cap, reject immediately.
- The delay must not block thread-pool threads (implementation detail of the middleware, invisible to callers).

Rejected alternative (soft threshold, e.g. `"80/2000/2/50"`: from 80 % of a limit on, the delay grows linearly): more parameters, less precise effect.

## Registration

The guard is registered explicitly; it is not wired implicitly by other helpers:

```csharp
IpBasedClientGuard.Register(services, configuration);
```

`SmartStandardsCheapInitializer` calls it explicitly. The middleware must be placed very early in the pipeline (before routing, authentication, static files) so that blocked clients consume as few resources as possible.

The templates demonstrate the usage by explicitly configuring:

```json
"AllowedClients": "localhost;{HOSTNAME}"
```

## Optional Reputation / Geo Hook (Opt-In)

An opt-in extension point lets applications plug additional checks into the guard, e.g. a synchronous `Func<IPAddress, bool>` (or a small interface with a refresh interval). An optional built-in provider could download a CIDR list from a URL periodically (e.g. daily) and match locally.

Research result (free, stable sources): per-request online lookup services are not suitable (rate limits, non-commercial-only terms). Downloadable lists matched locally are:

| Purpose | Source | Notes |
| --- | --- | --- |
| Block list | Spamhaus DROP / EDROP | CIDR text files, free, widely used. |
| Block list | FireHOL IP lists (GitHub) | Aggregated lists, e.g. `firehol_level1`. |
| Block list | Tor exit list (`check.torproject.org/torbulkexitlist`) | Plain IP list. |
| Country | DB-IP "IP to Country Lite" | CC BY 4.0, monthly, no account required. |
| Country | RIR delegated statistics (RIPE, ARIN, APNIC, LACNIC, AFRINIC) | Authoritative, daily, no license restrictions, coarser. |
| Country | MaxMind GeoLite2 / IP2Location LITE | Free, but account/license key and own license terms. |

Not recommended: DNSBL queries (e.g. `zen.spamhaus.org`; volume / usage restrictions, often blocked via public resolvers), ip-api.com (non-commercial, 45 requests/minute), AbuseIPDB free tier (about 1000 checks/day).

## Technical Notes

- HTTP/2 and HTTP/3 do not transmit reason phrases; the reason must additionally be sent as a response body text (and/or header).
- IPv4-mapped IPv6 addresses (`::ffff:a.b.c.d`) are normalized to IPv4 before matching.
- On DNS resolution failures the last known good result is kept.
- Invalid setting syntax fails fast at startup.
- Counters must be bounded in memory (expire idle client entries).

## Decisions

- Class name: `IpBasedClientGuard`.
- Sliding time windows for all limits.
- Delay stage: variant "wait for a free slot" (`ClientThrottleDelay`), see calibration below.
- `X-Forwarded-For` is ignored unless explicitly enabled by `ClientForwardedHeaderTrustedProxies` (see below).
- Not allowed clients get `403 Forbidden` with reason from an HTTP middleware (no connection abort), to keep the behavior diagnosable.
- No exempt paths.
- Settings are read once at startup (no runtime reload).
- Loopback (`127.0.0.1`, `::1`) is always allowed implicitly, independent of `AllowedClients`.
- Unit tests in a separate MSTest project under `dotnet/test`.

## Assumptions (to be confirmed)

- Without the optional delay stage, "throttling" means rejecting (`429` / `503`).
- Loopback bypasses the allow list and the per-IP limit, but counts towards the overall limit (local tools and side-by-side services must not lock themselves out, but cannot exhaust the service unnoticed either).
- When limit settings are missing, no limit applies (backward compatible); the templates set the recommended values explicitly.

## Open Questions

- None blocking; remaining details are decided during implementation and documented in the helper documentation below.

## Helper Documentation (draft, to become the dedicated doc of `IpBasedClientGuard`)

This section was the draft for the dedicated document; the current, authoritative version is [doc/ip-based-client-guard.md](../ip-based-client-guard.md).

### What it is - and what it is not

`IpBasedClientGuard` gives an ASP.NET Core service a minimal, settings-driven protection layer based on the caller's IP address: an allow list, per-IP call limits and an overall call limit with a gentle delay stage. It is meant for zero-trust setups in the own network and for prototypes exposed to the internet. It does **not** replace a firewall, WAF, reverse proxy or DDoS protection.

### Settings Overview

| Setting | Syntax | Default when missing | Template value | Purpose |
| --- | --- | --- | --- | --- |
| `AllowedClients` | `entry;entry;...` | `*` | `localhost;{HOSTNAME}` | Allow list of caller addresses. |
| `ClientPerIpCallLimit` | `perSec/perMin/perHour` | no limit | `20/600/20000` | Limit per client IP. |
| `ClientAlloverCallLimit` | `perSec/perMin/perHour` | no limit | `200/6000/200000` | Limit for all clients together. |
| `ClientThrottleDelay` | `maxDelayMs/maxWaitingPerIp/maxWaitingOverall` | no delay stage | `1000/4/100` | Gentle delay before rejecting. |
| `ClientForwardedHeaderTrustedProxies` | `entry;entry;...` (same syntax as `AllowedClients`, no `*`) | empty = `X-Forwarded-For` ignored | (not set) | Proxies whose `X-Forwarded-For` is trusted. |

A value of `0` in any limit segment means "no limit for this window".

### Calibration Rationale

**`ClientPerIpCallLimit` = `20/600/20000`**

- `20` per second: covers the initial burst of a browser SPA (HTML, scripts, several parallel API calls) and short parallel bursts of synchronous clients.
- `600` per minute: an average of 10 calls per second, i.e. half of the burst rate - bursts are fine, permanent full speed is not.
- `20000` per hour: an average of about 5.5 calls per second - a busy single client is fine, a runaway loop is not.
- Rule of thumb for own calibration: `perMin` about `perSec * 30`, `perHour` about `perMin * 33`.

**`ClientAlloverCallLimit` = `200/6000/200000`**

- About ten clients at full per-IP rate. For small services and prototypes this is far above normal load and far below what typically hurts a single ASP.NET Core instance. Raise it for services with many legitimate clients; it is a capacity guard, not a fairness rule.
- When exceeded, the guard throttles first the clients above their hour share, then minute, then second (the most persistent callers first).

**`ClientThrottleDelay` = `1000/4/100`**

- `1000` ms maximum delay: long enough to absorb the per-second window (a slot frees up within one second at most), short enough to stay far below typical client timeouts and not to feel "broken". Minute and hour windows cannot be absorbed by delaying and lead to direct rejection.
- `4` waiting requests per IP: browsers open about 6 parallel connections per host (HTTP/1.1); 4 lets a normal client slow down without failing while a flooding client gets rejected quickly.
- `100` waiting requests overall: bounds the resources (connections, memory) the delay stage itself may consume, so that it cannot become a DoS amplifier.
- Effect: synchronous clients that are simply "too fast" settle at the allowed rate without seeing errors.

**`AllowedClients` = `localhost;{HOSTNAME}`**

- The template value demonstrates the feature and gives a safe start: only the own machine. Extend it with the subnets or DNS names of the intended callers. `*` restores the ASP.NET Core default behavior.
- DNS names and `{HOSTNAME}` are resolved every 60 seconds; all resulting addresses are allowed; on resolution failure the last known result is kept.

### Responses

| Situation | Status | Reason phrase (HTTP/1.1) and body text | `Retry-After` |
| --- | --- | --- | --- |
| Address not in `AllowedClients` | `403 Forbidden` | `Client address <ip> is not allowed` | - |
| Per-IP limit reached (after delay stage) | `429 Too Many Requests` | `Rate limit reached for client <ip> (<window>)` | seconds until the violated window frees a slot |
| Overall limit reached (after delay stage) | `503 Service Unavailable` | `Service is busy - please retry later` | seconds until the violated window frees a slot |

The reason is always also sent as plain-text body, because HTTP/2 and HTTP/3 do not transmit reason phrases. Including the caller's own IP keeps the behavior diagnosable (typical case: the caller is behind a NAT or proxy it did not know about).

### Reverse Proxies

By default only the direct peer address (`RemoteIpAddress`) is used and `X-Forwarded-For` is ignored - otherwise any client could fake its address. Only if the direct peer matches `ClientForwardedHeaderTrustedProxies`, the right-most untrusted address of `X-Forwarded-For` is used as client IP.

### Diagnostics

- Rejections are logged via `DevLogger`, themselves rate-limited (at most one log entry per client IP and reason per minute) to avoid log flooding.
- At startup, the effective settings (including resolved DNS names) are logged once.

### Recommended Usage

- Internal service, known callers: `AllowedClients` with subnets/DNS names, limits as in the template.
- Prototype on the internet: `AllowedClients` = `*` (or the known countries/networks via the opt-in hook), limits and delay stage as in the template.
- Behind a reverse proxy: set `ClientForwardedHeaderTrustedProxies` to the proxy address(es), otherwise all calls appear to come from the proxy and share one per-IP budget.
