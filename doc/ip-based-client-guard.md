# IpBasedClientGuard

Lightweight, settings-driven protection of an ASP.NET Core service based on the caller's IP address: an allow list, per-IP call limits, an overall call limit and a gentle delay stage before rejection. Part of the package `SmartStandards.WebApiDependencies` (assembly `SmartStandards.WebApiDependencies.CheapInitializer`, namespace `Microsoft.AspNetCore`).

## Abstract and Motivation

Small services, internal APIs and prototypes often run without a dedicated gateway. They then answer every machine that can reach them, and a single runaway client (an endless retry loop, a misconfigured poller) can exhaust them. Setting up a firewall rule set, a reverse proxy or the ASP.NET Core rate limiter for every such service is usually skipped because it costs time.

`IpBasedClientGuard` closes this gap with **five top-level settings** in `appsettings.json` and **one explicit registration**:

- **zero-trust inside the own network:** a service only answers the machines it is meant for (`AllowedClients`),
- **some protection for prototypes reachable from the internet** ("better than nothing"),
- **protection against accidental overload:** per-IP and overall call limits over sliding windows, with a delay stage that slows down well-meaning but too fast clients instead of failing them.

It is deliberately **not** a firewall, WAF, reverse proxy or DDoS protection. Volumetric and distributed attacks, network-level spoofing, TLS-level abuse and authentication/authorization are out of scope; use a gateway, firewall or reverse proxy for those.

The technology-neutral rules (setting names, syntax, calibration, response semantics) are defined by the skill `lightweight-http-transport-protection` (repository AI-SKILLS-SMART). The same settings are meant to be used by other stacks (e.g. WordPress plugins), so operators find one consistent model everywhere.

## Positive Differentiation

| Alternative | Difference |
| --- | --- |
| Windows firewall / iptables rules | Need administrative rights and per-machine maintenance; settings are not shipped with the application and DNS names cannot be used. The guard travels with `appsettings.json` and supports DNS names and `{HOSTNAME}`. |
| ASP.NET Core `AddRateLimiter` (`Microsoft.AspNetCore.RateLimiting`) | Powerful but requires code per policy and partitioning, has no allow list and no multi-window (second/minute/hour) limit in one expression. The guard is configured by settings only and combines allow list, three windows, overall capacity guard and fair throttling. |
| `AllowedHosts` (host filtering) | Filters the requested **host name** (`Host` header), not the **caller**. Both settings complement each other. |
| Reverse proxy / API gateway (YARP, nginx, Azure API Management) | Full-featured, but an extra component to operate. The guard needs nothing but the package. |
| `UseForwardedHeaders` | Changes `RemoteIpAddress` globally and trusts proxies by `KnownProxies`/`KnownNetworks` in code. The guard evaluates `X-Forwarded-For` only for its own decision and only from proxies configured in `ClientForwardedHeaderTrustedProxies`. |

## Getting Started

### 1. Register the guard

When the `SmartStandardsCheapInitializer` is used, nothing has to be done: `SmartStandardsCheapInitializer.OnConfigureServices` calls

```csharp
IpBasedClientGuard.Register(services, config);
```

Without the CheapInitializer, call it yourself while configuring the services (before `builder.Build()`):

```csharp
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

IpBasedClientGuard.Register(builder.Services, builder.Configuration);

WebApplication app = builder.Build();
```

The guard inserts its middleware itself as the **first** middleware of the pipeline (via an `IStartupFilter`), so it runs before static files, routing, authentication and controllers. No `app.Use...` call is required.

### 2. Configure the settings

The templates (`AspNetCoreTemplate`, `WindowsServiceWithAspNetCoreTemplate`) ship the recommended values:

```json
{
	"AllowedHosts": "*",
	"AllowedClients": "localhost;{HOSTNAME}",
	"ClientPerIpCallLimit": "20/600/20000",
	"ClientAlloverCallLimit": "200/6000/200000",
	"ClientThrottleDelay": "1000/4/100"
}
```

This means: only the own machine may call the service; each caller may do at most 20 calls per second, 600 per minute and 20000 per hour; all callers together at most 200/6000/200000; callers which are slightly too fast are delayed up to one second instead of being rejected.

### 3. Allow further clients

Add the machines or networks which should be able to call the service:

```json
"AllowedClients": "localhost;{HOSTNAME};192.168.4.0/24;buildserver.corp.local"
```

Clients which are not allowed get `403 Forbidden` with the body `Client address <ip> is not allowed`. The address in the message helps to find the cause when a client is unexpectedly behind a NAT or proxy.

### 4. Switch the guard off

Remove the settings (or set `AllowedClients` to `*` and remove the limits). Missing settings mean "everybody allowed, no limits"; in this case no middleware is inserted at all.

## Settings Reference

| Setting | Syntax | Default when missing | Recommended template value | Purpose |
| --- | --- | --- | --- | --- |
| `AllowedClients` | `entry;entry;...` | `*` | `localhost;{HOSTNAME}` | Allow list of caller addresses. |
| `ClientPerIpCallLimit` | `perSec/perMin/perHour` | no limit | `20/600/20000` | Limit per client address. |
| `ClientAlloverCallLimit` | `perSec/perMin/perHour` | no limit | `200/6000/200000` | Limit for all clients together (capacity guard). |
| `ClientThrottleDelay` | `maxDelayMs/maxWaitingPerIp/maxWaitingOverall` | no delay stage | `1000/4/100` | Gentle delay before rejecting. |
| `ClientForwardedHeaderTrustedProxies` | `entry;entry;...` (same syntax as `AllowedClients`, but without `*`) | empty = `X-Forwarded-For` ignored | not set | Reverse proxies whose `X-Forwarded-For` is trusted. |

- A `0` in a limit segment means "no limit for this window" (e.g. `0/600/0` limits only the minute).
- A `0` in any segment of `ClientThrottleDelay` disables the delay stage. `maxDelayMs` is capped at 60000.
- Settings are read **once at startup**; changes require a restart.
- Invalid syntax stops the startup with a `FormatException` naming the setting and the invalid entry (fail fast).

### Allow-List Entries

| Entry | Example | Meaning |
| --- | --- | --- |
| `*` | `*` | Everybody allowed. |
| Single IP | `10.0.0.5`, `::1` | Exact match (IPv4 or IPv6). IPv4 must be written with all four octets. |
| Wildcard | `192.168.4.*`, `10.*.*.*` | IPv4 octet wildcard. |
| Range | `10.0.100.0-10.0.100.34` | Inclusive range (IPv4 or IPv6, both bounds of the same family). |
| CIDR | `192.168.4.0/24`, `fd00::/8` | Network prefix (IPv4 or IPv6). |
| DNS name | `buildserver.corp.local` | Resolved at startup and every 60 seconds; all resulting addresses are allowed. On resolution failure the last known good result is kept. |
| `localhost` | `localhost` | Loopback (`127.0.0.0/8`, `::1`). |
| `{HOSTNAME}` | `{HOSTNAME}` | The own machine name; resolved like a DNS name, all its addresses are allowed (so that calls via the own LAN address work). |

Matching rules:

- IPv4-mapped IPv6 addresses (`::ffff:a.b.c.d`, typical for dual-stack sockets) are normalized to IPv4 before matching.
- **Loopback is always allowed implicitly**, independent of `AllowedClients`, and bypasses the per-IP limit, but counts towards the overall limit. Local tools and side-by-side services cannot lock themselves out, but cannot exhaust the service unnoticed either.
- Requests without a peer address (in-memory hosting, e.g. `WebViewAspNetCoreAdapter` or `TestServer`) are treated as loopback.

## Behavior

### Sliding Windows

All limits use sliding windows (last second / last minute / last hour) instead of fixed calendar windows, so there is no "double burst" at a window boundary. Internally every window is divided into a fixed ring of buckets (second: 10 x 100 ms, minute: 60 x 1 s, hour: 60 x 1 min), so the memory per client is constant.

Windows are checked in the order **hour, minute, second**: the reported window (and the `Retry-After` value) is always the most persistent violation.

### Overall Limit and Fair Throttling

When `ClientAlloverCallLimit` is reached, the guard does not simply reject everybody. It first rejects the clients which are at or above their fair share (`limit / number of active clients`) of the reached window, again in the order hour, minute, second. Clients below their share are still served, until the overall count reaches 125 % of the limit (hard cap); from then on everybody is rejected until the window frees up.

### Delay Stage

If a request would exceed a **second** limit (per-IP or overall) and the window frees a slot within `maxDelayMs`, the request waits (non-blocking, `Task.Delay`) and is evaluated again afterwards. If it is still above the limit, it is rejected. Minute and hour violations are never delayed (they cannot be absorbed by a short delay) and are rejected directly.

At most `maxWaitingPerIp` requests per client and `maxWaitingOverall` requests in total may wait at the same time; above that, requests are rejected immediately. This bounds the connections and memory the delay stage itself can bind, so it cannot become an amplifier. If the client aborts the request while waiting, the waiting slot is released and nothing is written.

Effect: synchronous clients that are simply "too fast" settle at the allowed rate without seeing errors; flooding clients are rejected quickly.

### Responses

| Situation | Status | Reason phrase and plain-text body | `Retry-After` |
| --- | --- | --- | --- |
| Address not allowed | `403 Forbidden` | `Client address <ip> is not allowed` | - |
| Per-IP limit reached | `429 Too Many Requests` | `Rate limit reached for client <ip> (<second\|minute\|hour>)` | seconds until the violated window frees a slot (at least 1) |
| Overall limit reached | `503 Service Unavailable` | `Service is busy - please retry later` | seconds until the violated window frees a slot (at least 1) |

The reason is sent as reason phrase **and** as body (`text/plain; charset=utf-8`), because HTTP/2 and HTTP/3 do not transmit reason phrases. The 503 body intentionally contains no internal information.

### Reverse Proxies

By default only the direct peer address (`HttpContext.Connection.RemoteIpAddress`) is used and `X-Forwarded-For` is ignored - otherwise any client could fake its address.

Only if the direct peer matches `ClientForwardedHeaderTrustedProxies`, the guard walks `X-Forwarded-For` from right to left and uses the first address which is not itself a trusted proxy. Ports (`1.2.3.4:80`, `[::1]:80`) are accepted; an unparsable hop ends the trusted chain.

Behind a reverse proxy **without** this setting, all calls appear to come from the proxy: the proxy address must be in `AllowedClients`, and all callers share one per-IP budget.

### Diagnostics

- The effective settings (including the resolved DNS names) are logged once at startup via `DevLogger` (event kind `61000`).
- Rejections are logged as warnings at most once per minute per client address and reason (event kinds `61001` not allowed, `61002` per-IP limit, `61003` overall limit), so that the log cannot be flooded.

### Bounded State

Client entries idle for more than one hour (and without waiting requests) are removed; the cleanup runs at most once per minute during request evaluation. Log suppression entries expire after one minute.

## Advanced Examples

### Internal service in a zero-trust network

A backend service may only be called by the two frontend servers, the monitoring network and the developer machines; a busy frontend legitimately does more calls than a browser:

```json
"AllowedClients": "{HOSTNAME};frontend01.corp.local;frontend02.corp.local;10.20.30.0/24;10.99.0.10-10.99.0.40",
"ClientPerIpCallLimit": "100/3000/100000",
"ClientAlloverCallLimit": "300/9000/300000",
"ClientThrottleDelay": "1000/16/100"
```

Rationale: DNS names keep working when the frontends get new addresses (refresh every 60 s); the per-IP limit is raised because each frontend aggregates many users; `maxWaitingPerIp` is raised because a frontend uses many parallel connections.

### Prototype exposed to the internet behind a reverse proxy

```json
"AllowedClients": "*",
"ClientPerIpCallLimit": "10/200/2000",
"ClientAlloverCallLimit": "100/2000/20000",
"ClientThrottleDelay": "1000/4/50",
"ClientForwardedHeaderTrustedProxies": "10.0.0.5"
```

Rationale: everybody may call, but each real client (taken from `X-Forwarded-For`, because the proxy `10.0.0.5` is trusted) gets a small budget, and the overall limit protects the small instance. Without `ClientForwardedHeaderTrustedProxies` all internet users would share the proxy's per-IP budget.

### Batch client which must not be slowed down

Only limit the hour (protection against runaway loops), without second/minute limits and without delay stage:

```json
"ClientPerIpCallLimit": "0/0/50000"
```

## Requirements

| Id | Requirement | Realization |
| --- | --- | --- |
| R1 | Activation by one explicit registration; nothing active without it. | `IpBasedClientGuard.Register(services, config)`; called by `SmartStandardsCheapInitializer.OnConfigureServices`. Repeated calls have no effect. |
| R2 | Missing settings mean "open / unlimited" (backward compatible). | Defaults `*` / unlimited / no delay; inactive settings insert no middleware. |
| R3 | Earliest pipeline position. | `IStartupFilter` prepends the middleware before everything the application configures. |
| R4 | Fail fast on invalid configuration; read once at startup. | `ClientGuardSettings.Parse` throws `FormatException` naming setting and entry. |
| R5 | Allow list with IP, wildcard, range, CIDR, DNS names, `localhost`, `{HOSTNAME}`. | `ClientAddressMatcher`. |
| R6 | DNS refresh every 60 s with last-known-good on failure. | `ClientAddressMatcher.StartPeriodicDnsRefresh` / `RefreshDnsEntries`. |
| R7 | IPv4-mapped IPv6 normalization. | `ClientAddressMatcher.Normalize`. |
| R8 | Loopback always allowed, bypasses per-IP limit, counts overall. | `ClientGuardEngine.Evaluate`. |
| R9 | Sliding windows (second, minute, hour), no fixed calendar windows. | `SlidingWindowCounter`, `ClientCallCounters`. |
| R10 | Overall limit throttles the most persistent callers first (hour, minute, second). | `ClientGuardEngine` fair-share evaluation with hard cap (125 %). |
| R11 | Delay stage for the second window, non-blocking, capped per IP and overall. | `ClientGuardEngine.CanWait`, `IpBasedClientGuard.InvokeAsync` (`Task.Delay`). |
| R12 | Responses 403/429/503 with reason phrase, body text and `Retry-After`. | `IpBasedClientGuard.WriteRejectionAsync`. |
| R13 | Forwarded headers only from manually trusted proxies. | `ClientGuardEngine.ResolveClientAddress`. |
| R14 | Rate-limited rejection logging; effective settings logged at startup. | `ClientGuardEngine.ShouldLogRejection`, `DevLogger` calls in `IpBasedClientGuard`. |
| R15 | Bounded per-client state. | Fixed bucket rings; idle entries expire after one hour. |
| R16 | No exempt paths. | Every request is evaluated. |
| R17 | Unit tests for parsing, matching, window arithmetic and throttling order. | `dotnet/test/SelfHosting.Tests/IpBasedClientGuardTests.cs` (MSTest). |

## Artifacts (bottom-up)

| Artifact | File | Visibility | Responsibility |
| --- | --- | --- | --- |
| `ClientAddressRange` | `ClientGuard/ClientAddressMatcher.cs` | internal | Inclusive address range of one address family; single IPs, wildcards, ranges and CIDR networks are all represented as ranges. |
| `ClientAddressMatcher` | `ClientGuard/ClientAddressMatcher.cs` | internal | Parses an entry list (`Parse`), matches addresses (`IsMatch`), resolves DNS names periodically (`StartPeriodicDnsRefresh`), normalizes addresses (`Normalize`). |
| `CallLimit` | `ClientGuard/ClientCallLimiting.cs` | internal | Parsed `perSec/perMin/perHour` value (0 = no limit). |
| `SlidingWindowCounter` | `ClientGuard/ClientCallLimiting.cs` | internal | Counts events in a sliding window with a fixed bucket ring; computes the time until the count drops below a limit (`GetTicksUntilBelow`, source of `Retry-After` and delay duration). |
| `ClientCallCounters` | `ClientGuard/ClientCallLimiting.cs` | internal | Second/minute/hour counters plus waiting count of one client (or of all clients); `FindReachedLimit` checks hour, minute, second. |
| `ClientGuardSettings` | `ClientGuard/ClientGuardEngine.cs` | internal | Startup-parsed settings incl. defaults, validation and a readable `Describe()` for the startup log. |
| `ClientGuardDecision` / `ClientGuardVerdict` | `ClientGuard/ClientGuardEngine.cs` | internal | Result of an evaluation: `Allowed`, `Wait`, `NotAllowed`, `PerIpLimitReached`, `AlloverLimitReached`, the violated window and the ticks to wait / until free. |
| `ClientGuardEngine` | `ClientGuard/ClientGuardEngine.cs` | internal | Technology-independent core: client address resolution (`ResolveClientAddress`), evaluation and counting (`Evaluate`), waiting slot release (`EndWaiting`), log suppression (`ShouldLogRejection`), expiry. Time source injectable for tests. |
| `ClientGuardStartupFilter` | `IpBasedClientGuard.cs` | internal | `IStartupFilter` which prepends the middleware (only if the settings are not inactive). |
| `IpBasedClientGuard` | `IpBasedClientGuard.cs` | **public** | Entry point `Register(IServiceCollection, IConfiguration)`; middleware `InvokeAsync` and response/log writing. |

The engine is unit tested directly; the test project `SelfHosting.Tests` has access via `InternalsVisibleTo`.

## Open Topics

- Optional reputation / geo hook (opt-in extension point, e.g. periodically downloaded block lists such as Spamhaus DROP or DB-IP country data, matched locally) - see `doc/epics/epic-ip-based-client-guard.md`.
