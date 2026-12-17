---
name: most-important-details-for-smartstandards-aspnetcore-template
description: Mandatory compact entry skill for SmartStandards.AspNetCoreTemplate and its package SmartStandards.WebApiDependencies (.NET 10) - Program.Main startup pattern, LaunchProfileHelper (applying a launchSettings.json profile when an EXE is started directly with "LaunchProfile=<name>"), exposure levels Private/Internal/Public as launch profiles, the setting ProdMode (explicit replacement for IsDevelopment, drives the developer exception page), branch-specific appsettings files, and the SmartStandardsCheapInitializer. Use before changing code in this repository, and when writing or debugging Program.Main of a SmartStandards-style ASP.NET Core Web API, when deciding what is "development" behavior, when a service behaves differently started from Visual Studio vs. as EXE (e.g. falls back to port 5000), when appsettings.<Branch>.json files are involved, or when hosting an ASP.NET Core application in-memory inside WebView2 desktop windows (WebView2Template / WebViewAspNetCoreAdapter).
---

# Most important details for SmartStandards.AspNetCoreTemplate

Verified against the source at package version 10.0.14 (2026-10-19; source read, no runtime test). `ProdMode` / exposure levels: source after 10.0.20 (2026-12-17, unit tests `ProdModeTests`).

## Artifacts

| Artifact | Content |
| --- | --- |
| `dotnet/src/AspNetCoreTemplate` | Reference Web API; its `Program.Main.cs` is the canonical startup pattern (intentionally WITHOUT `SmartStandardsCheapInitializer`). |
| `dotnet/src/WebApiDependencies.CheapInitializer` | Package `SmartStandards.WebApiDependencies` (consumed as `SmartStandards.WebApiDependencies.net10.0`), assembly `SmartStandards.WebApiDependencies.CheapInitializer`, namespace `Microsoft.AspNetCore`. `net10.0` only; requires ASP.NET Core. Subfolder `SelfHosting/` = namespace `Microsoft.AspNetCore.SelfHosting` (class `SmartStandardsSelfHosting`). |
| `dotnet/src/WindowsServiceTemplate` | Windows service EXE without ASP.NET Core; T4 single files `WindowsServiceAdapter.cs`, `ConsoleAdapter.cs`. |
| `dotnet/src/WindowsServiceWithAspNetCoreTemplate` | ASP.NET Core Web API installable as Windows service; T4 single files `SelfHostingCertificateGenerator.cs`, `WindowsServiceAspNetCoreAdapter.cs` (+ linked `WindowsServiceAdapter.cs`). |
| `dotnet/src/AspNetCoreTemplate.Demo`, `AspNetCoreTemplateOLD`, `WebView2Template` | Demo, previous template and WebView2 template; not the reference pattern. |

Classes: `LaunchProfileHelper` and `SmartStandardsLaunchProfileExtensions` (file `SmartStandardsLaunchProfileExtensions.cs`), `SmartStandardsProdModeExtensions`, `SmartStandardsCheapInitializer`, `UjmwSwaggerSetupExtensions`, `SmartStandardsSwaggerGenOptionsConfigurator`, `SmartStandardsSwaggerStartupFilter`, `SmartStandardsAuthTokenConfigDocumentFilter` (file `SwaggerSetupExtensions.cs`).

## Why Launch Profiles Need a Helper

Visual Studio applies the selected profile of `Properties/launchSettings.json` (URLs, environment); IIS uses `web.config`. A directly started EXE ignores `launchSettings.json` and falls back to ASP.NET Core defaults (e.g. `http://localhost:5000`, environment `Production`). With the helper, a launcher or developer passes `LaunchProfile=<name>` on the command line and the application applies that profile itself while building the host.

## Template Structure Rules (decided 2026-12)

Templates must stay templates (updatable by copying a few files), so:

- **Two halves per host:** `Program.Main.cs` = stable hosting half (only the basic IOC order, visible, calls to helpers - never larger generic logic); application wireup = `Program.cs` when both halves live in the same project, `Program.Configure.cs` when the application half is distributed via a shared project (`AspNetCoreTemplate.Demo.projitems`). Hooks: `OnConfigureServices` / `OnRunApplication` (ASP), `CreateWorkers` / `OnRegisterConsoleCommands` (WindowsServiceTemplate).
- **Generic logic lives in exactly two places:** the NuGet package (ASP-only, never any Windows-service knowledge) or T4 single-file adapters (`WindowsServiceAdapter`, `WindowsServiceAspNetCoreAdapter`, `SelfHostingCertificateGenerator`, `WebViewAspNetCoreAdapter`). The two dimensions "installable as Windows service" and "ASP.NET Core web service" are combined by the glue adapter `WindowsServiceAspNetCoreAdapter`, not by code in `Program.Main.cs`.
- **Initialization levels:** `SmartStandardsSelfHosting` (namespace `Microsoft.AspNetCore.SelfHosting`) creates/configures the host (content root, launch profile, branch files, Kestrel certificate) and is a *lower/earlier* level than `SmartStandardsCheapInitializer`, which only wires services and middlewares of an existing host. Keep them in separate classes/namespaces.
- **Vanilla ASP template** (`AspNetCoreTemplate/Program.Main.cs`) stays explicit and minimal and demonstrates hosting without `SmartStandardsCheapInitializer` (only `LaunchProfileHelper` / `AddBranchSpecificConfigurationFiles`). Do not switch it to `CreateSelfHostingBuilder`.
- Console hints are generic: `LaunchProfileHelper` prints the missing-profile hint itself (once, interactive only, suppressed by `--urls` / `ASPNETCORE_URLS`); `WindowsServiceAdapter.PrintInstallationHints(...)` prints the install/status/uninstall commandlines.

## Startup Pattern (`Program.Main`)

The order matters: the environment must be known before `CreateBuilder`, the branch files before the configuration is consumed.

```csharp
string explicitLaunchProfile = null;
LaunchProfileHelper launchProfileHelper;
if (LaunchProfileHelper.TryPickLaunchProfileFromCommandlineArgs(args, out explicitLaunchProfile)) {
  launchProfileHelper = LaunchProfileHelper.CreateForCurrentLaunchsettingsJson();
}
else {
  launchProfileHelper = LaunchProfileHelper.CreateEmpty();
}

WebApplicationBuilder builder;
if (launchProfileHelper.TryGetAspEnvironmentNameFromLaunchProfile(explicitLaunchProfile, out string aspEnvironmentName)) {
  builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = aspEnvironmentName });
}
else {
  builder = WebApplication.CreateBuilder(args);
}

builder.AddBranchSpecificConfigurationFiles();

if (launchProfileHelper.TryGetUrlsFromLaunchProfile(explicitLaunchProfile, out string[] explicitUrls)) {
  builder.WebHost.UseUrls(explicitUrls);
}

// ... IConfiguration config = builder.Configuration;
builder.ApplyDevelopmentDefaultsUnlessProdMode();
// ... OnConfigureServices(builder.Services, config);
WebApplication app = builder.Build();

//setting 'ProdMode' (missing = derived from the environment name, see 'IsProdMode')
app.UseDeveloperExceptionPageUnlessProdMode(config);

app.UseDefaultFiles();
// ... OnRunApplication(...); app.Run();
```

Shortcut for URLs only: `webHostBuilder.UseUrlsFromLaunchProfileIfRequested(args)` (see pitfalls).

## Exposure Levels, Launch Profiles and `ProdMode` (decided 2026-12)

**Exposure level** is the shared mental model for "which world am I working in". It applies equally to addressing data backgrounds (databases) and services (endpoint resolving), and it is the name of the launch profile and of the ASP.NET Core environment:

| Exposure level | Meaning | Data background | Services | `ProdMode` default |
| --- | --- | --- | --- | --- |
| `Private` | Only on my machine (default profile of a developer). | Private (local) database, may be broken at any time. | Started locally; unknown targets fail loudly instead of falling back. | `false` |
| `Internal` | Shared work at lab level, no functional guarantee. | Shared development database. | Shared development/lab infrastructure. | `false` |
| `Public` | What end users work with ("the one" original of the deployed system). | Productive / standard database. | Productive infrastructure. | `true` |

- Further, explicitly named levels (e.g. a special data background defined by an administrator) are allowed; they count as `ProdMode = true` unless configured otherwise.
- A semantic target that is deliberately split uses a dot suffix (`<Target>@Public.Common`); the location with the most movement, which is addressed automatically, gets the name without suffix (design decision per target).
- Templates: `AspNetCoreTemplate` has the profiles `Private` and `Internal`; `WindowsServiceWithAspNetCoreTemplate` has `Private` and `SelfHost` (environment `Production`). Settings files: `appsettings.Private.json`, `appsettings.Internal.json` (plus branch variants).

**`ProdMode` replaces `IsDevelopment()`.** `IsDevelopment()` recognizes exactly one environment name, but "development" is 1:n (`Private` and `Internal` are both development). Therefore every development-only capability is bound to the explicit setting `ProdMode` (top-level key in the appsettings), evaluated by `config.IsProdMode(environment)` (class `SmartStandardsProdModeExtensions`):

1. Setting present -> its value (`true` / `false`, case-insensitive; anything else throws at startup).
2. Setting missing -> `false` for the well-known non-prod environments `Development`, `Dev`, `Local`, `Internal`, `Private` (case-insensitive), `true` for every other environment, including `Production` and a missing name (fail-safe).

- Do not call `IsDevelopment()` / `IsProduction()` in application code; use `IsProdMode`. `Local` and `Dev` are only accepted as legacy names.
- `app.UseDeveloperExceptionPageUnlessProdMode(config)` is called by the canonical `Program.Main` directly after `Build()`. It is idempotent (marker in `IApplicationBuilder.Properties`), so the CheapInitializer can call it too for hosts with an older `Main`.
- **Guard:** `ProdMode = true` while the environment is `Development` (`IsDevelopment()` is true) throws `InvalidOperationException` at startup - the framework would silently activate development behavior. Consequently `ProdMode: true` in `appsettings.Development.json` is forbidden; fix it by setting `false` or by finding out why the environment is `Development`.
- `builder.ApplyDevelopmentDefaultsUnlessProdMode()` (called by the canonical `Program.Main` after the configuration files and before `OnConfigureServices`, and by `CreateSelfHostingBuilder`) applies the builder-phase defaults that ASP.NET Core binds to the environment name `Development` to every environment with `ProdMode = false`: DI validation (`ValidateScopes`, `ValidateOnBuild`), user secrets (only if the application assembly has a `UserSecretsId` and the secrets file exists; inserted before the environment variables source, i.e. same precedence as the framework), static web assets. It also evaluates the guard fail-fast.
- Still not controllable by `ProdMode`: the implicit developer exception page of `WebApplication` for `Development` (harmless thanks to the guard). Prefer the exposure level names over `Development`.
- `WebViewAspNetCoreAdapter` hard-codes the environment `Development`, so `ProdMode: true` in a WebView2 host throws via the guard.

## LaunchProfileHelper Behavior

- **Argument:** the first argument starting with `LaunchProfile=` (case-insensitive) wins. An empty value counts as "not given".
- **Profile selection:** by name (case-insensitive) or, if the value is an integer, by index in the `profiles` section (`LaunchProfile=0` = first profile). An unknown name or an index out of range throws (fail-fast).
- **File lookup:** `launchSettings.json` is searched relative to the directory of the helper assembly (normally the output directory): `./`, `./Properties/`, `../Properties`, `../../Properties`. Set `Properties/launchSettings.json` to be copied to the output directory. If a profile was requested and no file is found, startup throws.
- **Applied values - only these two:** the environment name from `environmentVariables.ASPNETCORE_ENVIRONMENT` (fallback `DOTNET_ENVIRONMENT`) and the listening URLs from `applicationUrl` (split at `;`).
- **Not applied:** `commandName`, `launchBrowser`, `launchUrl`, `iisSettings`, and all other `environmentVariables` of the profile.
- **No argument:** nothing is changed; ASP.NET Core defaults apply. `TryPickLaunchProfileFromCommandlineArgs` prints a hint once (interactive starts without `--urls` / `ASPNETCORE_URLS`).
- **URL evaluation without a builder:** `LaunchProfileHelper.EvaluateListeningUrlsFromCommandlineArgs(args, out urls, out source)` (`--urls` > `LaunchProfile=` > `http://localhost:5000`), e.g. for install output.

## Branch-Specific Configuration Files

`builder.AddBranchSpecificConfigurationFiles()` determines the active Git branch (`git rev-parse --abbrev-ref HEAD`, run in the directory of the helper assembly) and adds, both optional, `appsettings.<Branch>.json` and `appsettings.<Environment>.<Branch>.json`.

Precedence (later wins): `appsettings.json` → `appsettings.<Environment>.json` → (user secrets, environment variables, command-line args) → `appsettings.<Branch>.json` → `appsettings.<Environment>.<Branch>.json`.

- Branch files are appended after `CreateBuilder`, so they **override environment variables and command-line arguments**.
- Without Git (not installed, not in `PATH`, no repository - the normal case on deployed servers) nothing is added; branch files only affect developer checkouts.
- Branch names are used verbatim: `feature/x` yields a path into a subfolder (effectively unusable); a detached HEAD yields `appsettings.HEAD.json`.
- File paths are relative to the content root.

## SmartStandardsCheapInitializer (Overview)

`SmartStandardsCheapInitializer.OnConfigureServices` / `OnRunApplication` provide a default wiring: SmartStandards logging, `IpBasedClientGuard`, controllers, UJMW (`UseCombinedDynamicAssembly`), SmartStandards-flavored Swagger (`AddSwaggerGenSmartStandardsFlavored`), static files, SmartAmbience `UseAmbientFieldAdapterMiddleware`, developer exception page via `UseDeveloperExceptionPageUnlessProdMode` (no-op when `Program.Main` already applied it; see `ProdMode` above), HTTPS redirection, permissive CORS, authorization, `MapControllers`.

## IpBasedClientGuard (allow list and call limits)

`IpBasedClientGuard.Register(services, config)` (public; files `IpBasedClientGuard.cs`, `ClientGuard/*.cs`) is called by the CheapInitializer and prepends its middleware as the first one via `IStartupFilter`. Top-level settings `AllowedClients`, `ClientPerIpCallLimit`, `ClientAlloverCallLimit`, `ClientThrottleDelay`, `ClientForwardedHeaderTrustedProxies`; missing = open/unlimited (no middleware inserted); read once at startup, invalid syntax throws. The templates set `AllowedClients: localhost;{HOSTNAME}` - other machines get 403 until the setting is extended. Loopback and requests without peer address (in-memory hosting) are always allowed. Technology-neutral rules: skill `lightweight-http-transport-protection`; full documentation: `doc/ip-based-client-guard.md`; tests: `dotnet/test/SelfHosting.Tests/IpBasedClientGuardTests.cs` (`InternalsVisibleTo`). Log event kind ids 61000-61099.

## Swagger Security per API Group (`AddSwaggerGenSmartStandardsFlavored`)

Two overloads; details and requirements in `doc/Swagger-Security-per-ApiGroup.md`. Origin: section 6 of
`AccessTokenManager-Refactoring.md` in the AuthTokenHandling repository.

- `AddSwaggerGenSmartStandardsFlavored(Func<string, string> oAuthUrlResolver = null)` - legacy/fallback, unchanged:
  global `Bearer` (ApiKey header) plus OAuth implicit flow from the config keys `OAuthClientIdForSwaggerUi`,
  `OAuthAuthorizeUrlForSwaggerUi`, `OAuthScopeExpressionForSwaggerUi`. Used by the CheapInitializer.
- `AddSwaggerGenSmartStandardsFlavored(Func<string, KeyValuePair<string, AuthTokenConfig>[]> authTokenConfigResolver)` -
  delegate path (apiGroupName -> token source id + config; intended implementation: static method of
  `AccessTokenManager`). Config keys above are ignored. Per document (= API group): one security scheme per token
  source (scheme name = token source id) plus one requirement per token source (alternatives).
- `AddSwaggerGenSmartStandardsFlavored(AuthTokenConfig authTokenConfig)` - convenience: one instance for all groups,
  token source id `default` (`UjmwSwaggerSetupExtensions.DefaultTokenSourceId`); delegates to the resolver overload.
  The instance is captured by reference, later property changes are reflected.
- `IssueMode` mapping: `OAUTH_CIBA_CODEGRAND[_HTTPGETONLY]` -> `authorizationCode` (`AuthEndpointUrl`,
  `RetrieveEndpointUrl` as token URL); `OAUTH_IMPLICIT_FLOW` -> `implicit`; others -> HTTP `bearer`. Missing URLs throw.
- `{RequestBaseUrl}` in flow URLs is replaced per request (`PreSerializeFilters`) with `scheme://host[:port]` plus
  path base, no trailing slash; plain, case-sensitive.
- Swagger UI: client id = first non-empty `ClientId` of an OAuth config (only one global client id possible);
  `OAuthUsePkce()` if any code flow exists.
- Late evaluation (avoids initialization order problems): the resolver is never called while services or the pipeline
  are configured. Documents: per request of `docs/schema/<group>.json` (document filter). Swagger UI client id / PKCE:
  per (re)load of the UI (`/docs`, `/docs/`, `/docs/index.html`, `/docs/index.js`) via a small middleware that updates
  the captured `SwaggerUIOptions.OAuthConfigObject`; this works because `SwaggerUIMiddleware` (Swashbuckle 10.1.7)
  serializes its options per request without caching (verified via reflection, no internal cache field). Re-check
  this when upgrading Swashbuckle.
- Compatibility rules (keep!): never change the legacy overload or its output; no optional parameters on the new
  overload. Only source-level edge case: a literal `AddSwaggerGenSmartStandardsFlavored(null)` is ambiguous (CS0121).
- Scopes are transported via `AuthTokenConfig.Claims["scope"]` (if `Claims` is not null and contains the key; value
  split by blank). They fill the `scopes` of the OAuth flow (label `Scope: <scope>`) and the requirement of OAuth2
  schemes; Bearer schemes get no scopes (OpenAPI 3.0). Values are used literally (no prefix handling, no
  placeholder resolution).

## WebView2Template: In-Memory Hosting in a Desktop Window

`dotnet/src/WebView2Template/WebViewAspNetCoreAdapter.cs` (embedded into consumers via `WebViewAspNetCoreAdapter.tt`, see `dotnet-t4-source-embedding`) runs a complete ASP.NET Core pipeline in-memory (`UseTestServer`) and serves it to one or more WebView2 controls under a base address (default custom scheme `app://local`). The same application (hooks `OnConfigureServices` / `OnRunApplication`) can therefore be hosted as a web service and as a desktop application. Verified against the source (2026-11-18, no runtime test of the points below).

Behavior that shapes the application design:

- **No network port.** The pipeline is only reachable from the attached WebViews. Other devices (e.g. tablets) need a separate Kestrel host; if a process runs both, create shared application singletons (engines, sockets, files) once in the host process and register them as instances in both hosts, never via DI factories per host.
- **No WebSockets.** Requests travel through `CoreWebView2.WebResourceRequested`, which does not carry WebSocket upgrades. SignalR degrades to long polling there.
- **Requests are handled asynchronously on the UI thread.** `OnWebResourceRequested` is `async void`: it takes a deferral, awaits the TestServer (thread pool) and resumes on the UI thread (WinForms synchronization context), so all `CoreWebView2` objects are touched there only. Request and response bodies are fully buffered. Never reintroduce `Invoke` plus an `Application.DoEvents()` wait loop: nested message pumping nested the requests into each other (hanging responses up to a `StackOverflowException`; fixed 2026-11-18, ported from BEYOND-light). Nothing may escape the `async void` handler (errors become a 500 error page; the deferral is always completed). Early requests wait up to 30 s for the host to start. Code running inside the pipeline (thread pool) must marshal UI work with `BeginInvoke`, never with a blocking `Invoke`.
- **Server push into the page** is possible natively: `CoreWebView2.PostWebMessageAsJson` from the host, received in the page via `window.chrome.webview.addEventListener("message", ...)`; the page talks back with `window.chrome.webview.postMessage(...)` (`WebMessageReceived`).
- **`window.open` is swallowed** (`_ForceKeepingOriginalWindow = true`): the target URL is navigated in the same WebView. Additional windows must be opened natively by the host (new form + WebView2 + `Attach`).
- **Default context menus are enabled** by `ConfigureNewWindow`. Applications using the right mouse button (custom context menus, 3D navigation) set `CoreWebView2.Settings.AreDefaultContextMenusEnabled = false` after `Attach` (in their own `CoreWebView2InitializationCompleted` handler, registered after calling `Attach`, so it runs after the adapter's handler).
- **`Attach` resolves the parent form** with `FindForm()`: call it after the WebView2 control has been added to its form (e.g. in `Form.Load`).
- **Custom scheme and scripts:** classic (non-module) scripts are the safest choice under the custom scheme; bundlers can emit a single IIFE bundle loaded with `defer`. Redirects under custom schemes are followed manually by the adapter.
- Several WebViews (windows) can be attached to one adapter; they share one WebView2 environment folder (`%LOCALAPPDATA%\<assembly>\WebView2Env`).

## Known Pitfalls

- `CreateForCurrentLaunchsettingsJson(throwIfNotFound: false)` still throws when no file is found, because the internal lookup `TryFindLaunchSettingsFile` throws instead of returning `false`. This also affects `UseUrlsFromLaunchProfileIfRequested`. Known defect in 10.0.14; fix it here, do not work around it in consuming code.
- The helper writes probe paths to the console during lookup.
- WebView2Template: no WebSockets, swallowed `window.open`, enabled default context menus - see the WebView2Template section.
- WebViewAspNetCoreAdapter has known open defects (as of 2026-11-25), details and proposed fixes in `doc/WebView2Template-Open-Issues.md`: redirects of fetch/XHR requests navigate the whole page away (no `ResourceContext` check); multi-value response headers are joined with a comma (breaks `Set-Cookie`); `HttpClient.Timeout` of 30 s aborts long requests (SignalR long polling, SSE, long operations); `Dispose()` throws before the host has started. Requests now run truly in parallel (behavior change of the stack overflow fix). Check this document before relying on these areas and remove fixed entries there.

## Related Skills

- `ujmw`, `smart-ambience`, `smartstandards-logging` (components wired by the CheapInitializer).
- Consumer-specific usage (e.g. mandatory launch profiles, launcher tools) belongs in consumer-owned skill collections and only references this skill.
