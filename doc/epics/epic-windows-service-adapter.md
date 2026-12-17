# Epic: WindowsServiceAdapter (optional Windows Service hosting for ASP.NET Core EXEs and console utilities)

Status: **implemented** (chapters 1-7, backlog 7.10 steps 1-5); **pending: manual verification on a test machine** (7.10 step 6)

Implementation state:

- `dotnet/src/WindowsServiceTemplate` (demo EXE `TemplateWindowsService`, net10.0) contains `WindowsServiceAdapter.cs` (SCM detection without P/Invoke, `sc.exe` based install/uninstall/status with `--force`, `--start`, `--start-type`, `--description`, `--elevate`, ServiceBase hosting, foreground `Run` mode, `WorkerThreadHost`, `WindowsServiceCommands`) and `ConsoleAdapter.cs` (reflection commands, F1 help, TAB completion, history, JSON for complex values).
- `T4/WindowsServiceAdapter.tt` and `T4/ConsoleAdapter.tt` embed the sources into consuming projects (excluded from compilation in the demo project; the raw GitHub URLs only resolve after pushing to branch `10.0`).
- `AspNetCoreTemplate/Program.cs` is unchanged again (the commented opt-in lines were removed per D1).
- `WebApiDependencies.CheapInitializer/CheapInitializer.SelfHosting.cs`: `CreateSelfHostingBuilder(args)` (content root rule 7.4, `LaunchProfile=`, branch config), `UseConfiguredSelfHostingCertificate()` (modes `None`/`Store`/`File`), `UseSelfHostingCertificate(cert)`, `RemoveHttpsUrls(reason)`. `LaunchProfileHelper` now finds `launchSettings.json` next to the EXE independent of the current directory and no longer throws inside the lookup.
- `WindowsServiceAdapter.cs`: `AdditionalInstallActions` / `AdditionalUninstallActions` hooks (`WindowsServiceInstallContext`), program-based firewall rule on install (default on, `CreateFirewallRuleOnInstall`, opt-out `--no-firewall-rule`), removal on uninstall, commands `OpenFirewall` / `CloseFirewall`.
- `dotnet/src/WindowsServiceWithAspNetCoreTemplate` (EXE `TemplateWindowsServiceWebApi`, output `dist/bin-net10.0-WindowsServiceWebApi`): wire-up per 7.3, links `WindowsServiceAdapter.cs`, references `Microsoft.Extensions.Hosting.WindowsServices`, launch profile `SelfHost` (`https://*:5443;http://*:5080`), `SelfHostingCertificateGenerator.cs` + `T4/SelfHostingCertificateGenerator.tt` (mode `AutoGenerate`, `/ca.crt`, uninstall switch `--remove-ca`). `appsettings.Private.json` (launch profile `Private`) sets `Mode = Default` so Visual Studio keeps using the dev certificate.
- Not yet verified: real SCM install/start/stop, firewall rule, certificate generation and browser trust (requires an elevated shell / test machine), Linux run.

## 1. Abstract and Motivation

Many SmartStandards-style executables must run unattended on Windows servers. Today this needs either IIS (only for ASP.NET Core), a task scheduler workaround, or a hand-written `ServiceBase` per project. Historic KornSW solutions exist (`SmartCoreFx.WindowsServiceBase`, .NET Framework / VB.NET, `InstallUtil`-based), but they are not usable on .NET 10 and are tied to a framework base class.

Goal of this epic: a **single, self-contained code file `WindowsServiceAdapter.cs`** - analogous to `WebViewAspNetCoreAdapter.cs` - that

- turns an **ASP.NET Core EXE** into an installable Windows service,
- turns a **console utility without ASP.NET Core** into an installable Windows service,
- lives in a full demo project (a console utility) inside this repository,
- and can be embedded into consumers via a **T4 template** (`WindowsServiceAdapter.tt`), the same way `WebViewAspNetCoreAdapter.tt` works.

The feature is strictly **optional and additive**: an application that contains the adapter must behave exactly as before in every hosting mode it already supported.

Explicit non-requirement: WinForms EXEs with WebView2 (`WebView2Template`) - Windows service hosting is irrelevant there.

## 2. Requirements

| ID | Requirement | Applies to |
| --- | --- | --- |
| R1 | Optional: without explicit opt-in (install switch / service start by the SCM) the adapter has no observable effect. | ASP, Util |
| R2 | ASP: no restrictions or side effects when the EXE is started by double-click / directly (self-hosting, Kestrel). | ASP |
| R3 | ASP: no restrictions or side effects when hosted in IIS via `web.config` (`AspNetCoreModuleV2`, in-process or out-of-process). | ASP |
| R4 | ASP: coexistence with `LaunchProfile=<name>` (`LaunchProfileHelper`) and branch-specific appsettings; none of the existing startup steps may be skipped or reordered. | ASP |
| R5 | Util: no restrictions or side effects when started by double-click (interactive console mode). | Util |
| R6 | Util: no restrictions or side effects when started with a command-line argument as a plain foreground worker process (no service, no interaction). | Util |
| R7 | Starting the EXE outside the SCM must never produce "Cannot start service from the command line or a debugger. A Windows Service must first be installed..." or any similar complaint. | ASP, Util |
| R8 | Linux / macOS: nothing may throw. Service-related code paths must be skipped (or report "not supported") without exceptions; Windows-only APIs must be guarded (`OperatingSystem.IsWindows()`). | ASP, Util |
| R9 | Install and uninstall via command line, in both variants. | ASP, Util |
| R10 | Install/uninstall must work **maximally robust**: detect an existing registration (by name and by image path), handle running services (stop with timeout), handle "marked for deletion", detect missing admin rights, return meaningful exit codes, be idempotent where reasonable (`force` / re-install). | ASP, Util |
| R11 | Util variant uses the interactive command-line helper (`ConsoleAdapter`, KornSW) in which functions are registered and invoked interactively; that interactive mode is to be perfected as part of this epic. | Util |
| R12 | Single code file, embeddable via T4 (`#if !UsedByT4`, `namespace TemplateNamespace`, public-to-internal rewriting as in `WebViewAspNetCoreAdapter.tt`). | ASP, Util |
| R13 | Demo project in this repository: a full console utility using the adapter. | Util |

## 3. Collected Knowledge

### 3.1 How a service EXE can be started as a normal console application (the "trick")

The message "Cannot start service from the command line or a debugger..." is produced by `ServiceBase.Run(...)` when the process was **not** started by the Service Control Manager (SCM): `StartServiceCtrlDispatcher` fails and the framework reports it. The solution is therefore simply: **decide before calling `ServiceBase.Run` whether the process was started by the SCM**, and only then call it. Otherwise run the normal console/host code path.

Detection variants:

| Variant | Source | Notes |
| --- | --- | --- |
| `Environment.UserInteractive == false` | `SmartCoreFx.WindowsServiceBase` (`ServiceApp.vb`: `_RunAsExe = System.Environment.UserInteractive`) | Proven in the legacy world. Weakness: also `false` in other non-interactive contexts (e.g. scheduled tasks without desktop, some CI agents, IIS worker processes) - so not sufficient alone for ASP/IIS coexistence. On non-Windows always `true`. |
| `WindowsServiceHelpers.IsWindowsService()` | `Microsoft.Extensions.Hosting.WindowsServices` | Checks `OperatingSystem.IsWindows()`, then whether the parent process is `services.exe` (session 0). Returns `false` on Linux, under IIS (`w3wp.exe` parent), in Visual Studio and on double-click. Recommended primary check. |
| Own parent-process check | - | Re-implementation of the above without the package dependency (would need process/parent PID access - on .NET without P/Invoke only via WMI/`Process` heuristics; not preferred). |

With the modern hosting stack, `builder.Services.AddWindowsService()` (or `UseWindowsService()`) is **a no-op if `IsWindowsService()` is `false`**. This already satisfies R2, R3, R7 and R8 for ASP.NET Core by design. When active, it registers `WindowsServiceLifetime` (SCM start/stop mapped to `IHostApplicationLifetime`), sets the content root to `AppContext.BaseDirectory` and adds the EventLog logger.

### 3.2 Legacy implementation: `SmartCoreFx.WindowsServiceBase` (KornSW, VB.NET, .NET Framework)

Location: `SmartCoreFx/SmartCoreFx/SmartCoreFx.WindowsServiceBase` (consumer: `SmartCoreFx.ProcessHost/WinServiceEntryPoint.vb`). Upstream: https://github.com/KornSW/SmartCoreFx

- **Entry pattern:** `Shared Sub Main` creates the service class (`Inherits WinServiceBase`, `<RunInstaller(True)>`) and calls `Run(arguments)`.
- **Abstract hooks:** `ServiceInitializing(workerMethods As IList(Of Action(Of CancellationToken)), commandLineServices As IList(Of Object)) As Boolean` and `ServiceTerminating()`. Workers are loop bodies; `commandLineServices` are objects whose methods are exposed in the interactive console.
- **Command-line switches:** `-i [serviceName] [title]` = install, `-u [serviceName]` = uninstall, `force` = re-install if already installed, `-r` = auto-start the workers in EXE mode. Default service name = `ApplicationProductName.ToCamelCase()`.
- **Mode decision:** `_RunAsExe = Environment.UserInteractive`.
	- EXE mode: attach console logging; register `ICommonServiceConsoleCommands` (`StartProcessing`, `Install`, `Uninstall`, `Exit`) plus the `commandLineServices` into `ConsoleAdapter`; print all commands; enter the console loop. On unhandled exceptions: "Hit return to shutdown the service... (you can attach a debugger before hitting return)".
	- Service mode: nested private class `WindowsServiceAdapter : ServiceBase` whose `OnStart(args)` calls `SetArguments` + `StartProcessing` and whose `OnStop` calls `Shutdown`; started with `ServiceBase.Run(service)`.
- **Workers:** one thread per worker method, loop until the shutdown token is cancelled, `Thread.Sleep(1)` as CPU protection, exception back-off `Thread.Sleep(4 ^ exCounter)`; shutdown waits `ThreadShutdownTimeoutSec` (5 s) and then `Environment.Exit(0)`.
- **Install/uninstall:** via `InstallUtil.exe` (hard-coded `C:\Windows\Microsoft.NET\Framework\v4.0.30319\InstallUtil.exe`) and a `ProjectInstaller` (`ServiceInstallerBase`: `StartType = Automatic`, `Account = LocalSystem`, description from assembly). Because InstallUtil instantiates the installer in a separate context, name/title are passed through a side file `<exe>.setup` (line 1 = service name, line 2 = display name).
- **Robustness found there:** existence check via `ServiceController.GetServices()`; "already installed" -> error unless `force`; uninstall stops a running service first; post-check whether the service still exists ("maybe a reboot is required"); return codes 0 = ok, 1 = precondition, 2 = not (un)installed, 3 = exception; `Thread.Sleep(2000)` so the user can read the message.

Lessons for .NET 10:

- `InstallUtil`, `System.Configuration.Install`, `ProjectInstaller` and `<RunInstaller>` **do not exist** on .NET (Core). Install must use `sc.exe`, the SCM API (P/Invoke `advapi32` - user preference: avoid) or PowerShell `New-Service`.
- The `.setup` side file is only an InstallUtil workaround and is not needed with `sc.exe`.
- The mode decision via `Environment.UserInteractive` should be replaced/complemented by the SCM parent check (see 3.1).

### 3.3 Interactive command-line helper: `ConsoleAdapter` (KornSW, in KVU)

Location: `KVU/GeneratorExe/Utils/ConsoleAdapter.cs` (`//v 21.09.2023`, `namespace Utils`, `internal class ConsoleAdapter : IDisposable`), consumer `KVU/GeneratorExe/Program.cs` (`kvu.exe`, net10.0). A VB.NET predecessor exists commented-out in `SmartCoreFx.WindowsServiceBase/ConsoleAdapter.vb`; the active legacy one comes from the `KSW.Base` / `ConsoleSupport` package.

Public API:

- `static ConsoleAdapter GetInstance()` (singleton)
- `RegisterInvokationTarget<T>(T instance)`, `RegisterInvokationTarget(object instance)`, `RegisterInvokationTarget(Type targetType, object instance)` - every public, non-generic, non-special method of the target type becomes a command (first registration of a name wins; overloads are not supported).
- `EnterConsoleLoop()` / `EnterConsoleLoop(CancellationToken)` - prompt `> `, `exit` leaves the loop.
- `InvokeCommand(string[] args)` / `InvokeCommand(string commandLine)` - non-interactive invocation (uses `CommandLineParser` from `Utils/CommandlineParser.cs`).
- `PrintAllComands()`, `ReadLine()`, `Write(...)` / `WriteLine(...)` (optionally colored).

Behavior:

- **Mode switch in KVU:** `args.Length == 0` -> interactive (`Console.SetWindowSize(120, 50)` in try/catch, welcome text, "hit F1..."), otherwise one-shot command `adapter.InvokeCommand(args)`.
- **Line editor:** Up/Down = history, Tab / Shift+Tab = cycling auto-completion of command names, F1 = help (all commands, matching commands, or full help of the current command), Esc = clear line, Backspace.
- **Help:** signature `Name <Param(Type)> [Opt(Type)=default]` plus XML documentation of the method and its parameters (`GetDocumentation()` from `XmlCommentAccessExtensions.cs`, needs `GenerateDocumentationFile`).
- **Parameter binding:** positional; count validated against min/max (optional parameters -> `Type.Missing`); conversion via enum names, `string`, `bool` (`1`/`0`), any static `TryParse(string, out T)`, or JSON if the text starts with `{`.
- **Result:** non-null return values are serialized as indented JSON (`System.Text.Json`).
- **Foist output:** `Write`/`WriteLine` from other threads (e.g. logging of workers) are inserted above the current prompt line without destroying the user's partial input.
- **Errors:** argument errors print "Correct usage"; `TargetInvocationException` prints the inner message.

Known weaknesses (candidates for "perfecting", see 5.4):

- Left/Right/Delete do not edit (cursor is reset); no Home/End; Ctrl+V paste not implemented (commented out); no quoting-aware input echo.
- `Console.ReadKey` throws when input is redirected (`Console.IsInputRedirected`) - no fallback to `Console.ReadLine`.
- `InvokeCommand` is `void`: no exit code propagation; KVU always returns 0 after a one-shot command even if it failed.
- No command name aliases, no grouping/categories, no hidden commands, no overload support, no named arguments (`-name value`).
- Singleton plus `System.Text.Json` (user preference: Newtonsoft.Json) plus dependencies to `CommandLineParser` and `XmlCommentAccessExtensions` (three files).
- `Console.SetWindowSize/SetBufferSize` are Windows-only (guarded by try/catch only).
- Interactive exit only via `exit`; Ctrl+C handling is up to the host.

### 3.4 Current state of this repository

- `dotnet/src/AspNetCoreTemplate/Program.cs`: `Main` -> `LaunchProfileHelper` -> `WebApplication.CreateBuilder` -> `AddBranchSpecificConfigurationFiles()` -> `UseUrls` -> `OnConfigureServices` -> `Build` -> `OnRunApplication` -> `app.Run()`. No Windows service support, no `Microsoft.Extensions.Hosting.WindowsServices` reference.
- `dotnet/src/AspNetCoreTemplate/web.config`: `AspNetCoreModuleV2`, `processPath="dotnet"`, `hostingModel="inprocess"`.
- `dotnet/src/WebView2Template/WebViewAspNetCoreAdapter.cs` + `.tt`: reference for the single-file + T4 embedding approach (download from `raw.githubusercontent.com/.../refs/heads/10.0/`, `#if !UsedByT4` blocks, using aggregation, `namespace TemplateNamespace` replaced by the consumer namespace, `public` -> `internal`, all classes become `partial`).

## 4. Technical Notes for the .NET 10 Implementation

### 4.1 Mode matrix

| Start context | Detected as | ASP behavior | Util behavior |
| --- | --- | --- | --- |
| Double-click / console, no args | interactive | unchanged self-hosting (Kestrel) | interactive `ConsoleAdapter` loop |
| Console with a command as args | command | unchanged self-hosting (args are configuration) | one-shot command, exit code |
| Console with worker switch (e.g. `run`) | foreground worker | - | workers run in foreground until Ctrl+C / SIGTERM (also Linux/Docker/systemd) |
| IIS (`w3wp.exe` / ANCM) | not a service | unchanged | - |
| SCM (`services.exe` parent) | Windows service | `WindowsServiceLifetime` | `ServiceBase.Run` (or generic host with `WindowsServiceLifetime`) running the workers |
| Install / uninstall switch | admin command | install/uninstall, then exit **before** the host is built | same (also available as interactive commands) |
| Linux / macOS | never a service | unchanged | unchanged; install/uninstall report "not supported" |

### 4.2 Install/uninstall robustness checklist (`sc.exe` based)

- Guard everything with `OperatingSystem.IsWindows()`.
- Admin check (`WindowsPrincipal.IsInRole(WindowsBuiltInRole.Administrator)`); optional self-elevation by re-starting with verb `runas`.
- Existing registration: by service name (`ServiceController.GetServices()`) **and** by image path (registry `HKLM\SYSTEM\CurrentControlSet\Services\<name>\ImagePath`) to detect "same name, other EXE" and "same EXE, other name".
- Same EXE already registered: no-op or update (`sc config`) instead of failing; other EXE under the same name: fail unless `force`.
- Running service: stop and wait with timeout (`WaitForStatus`), then delete.
- Error 1072 "marked for deletion" (open `services.msc`, open handles): detect and report clearly, retry with back-off.
- `binPath=` must quote the EXE path and may carry service arguments (e.g. `LaunchProfile=<name>` for ASP); remember `sc.exe` syntax requires a space after `=`; use `ProcessStartInfo.ArgumentList`.
- The EXE must be a native apphost (`<name>.exe`), not `dotnet <name>.dll`.
- Optional settings: display name, description (`sc description`), start type (`auto`, `delayed-auto`, `demand`), account (LocalSystem default, `NT SERVICE\<name>` virtual account, or user/password), recovery actions (`sc failure ... actions= restart/60000`).
- Post-check after every operation and deterministic exit codes.
- Logging via SmartStandards `DevLogger`; console output colored but without blocking `Sleep` in non-interactive mode.

### 4.3 Service-mode pitfalls

- Working directory of a service is `C:\Windows\System32`: use `AppContext.BaseDirectory` for content root / relative files - but only in service mode (no side effect in the other modes).
- `LaunchProfileHelper` already resolves `launchSettings.json` relative to the assembly directory, branch-specific config runs `git` in the assembly directory - both are compatible.
- SCM start timeout (default 30 s): long initialization must not block `OnStart`.
- Stop: honor `ServiceBase.RequestAdditionalTime` / host shutdown timeout.

## 5. Proposed Design (draft, subject to the open questions)

### 5.1 Artifacts

| Artifact | Content |
| --- | --- |
| `dotnet/src/WindowsServiceTemplate/` | New demo console utility (net10.0) with demo commands and a demo worker. |
| `dotnet/src/WindowsServiceTemplate/WindowsServiceAdapter.cs` | The single embeddable file (namespace `TemplateNamespace`, `#if !UsedByT4` for demo-only parts). |
| `dotnet/src/WindowsServiceTemplate/WindowsServiceAdapter.tt` | T4 downloader analogous to `WebViewAspNetCoreAdapter.tt`. |
| `dotnet/src/AspNetCoreTemplate/Program.cs` | Optional opt-in lines (install/uninstall switch before `CreateBuilder`, `AddWindowsService()`); only if decided (see questions). |
| `doc/` + project skill | Documentation of usage and decisions once implemented. |

### 5.2 Sketch of the public surface (names are proposals)

- `WindowsServiceAdapter.IsRunningAsWindowsService()` - never throws, `false` on non-Windows.
- `WindowsServiceAdapter.TryHandleServiceCommandlineArgs(string[] args, out int exitCode)` - recognizes install/uninstall switches, executes them and tells `Main` to return; untouched args otherwise (ASP and Util).
- `WindowsServiceAdapter.Install(...)` / `Uninstall(...)` / `GetRegistrationInfo(...)` - robust `sc.exe` operations (4.2), also usable as interactive commands.
- Util hosting: `WindowsServiceAdapter.RunWorkers(Action<CancellationToken>[] workers, ...)` choosing SCM mode or foreground mode.

### 5.3 Embedding

Same mechanics as `WebViewAspNetCoreAdapter.tt`. Open: whether `ConsoleAdapter` becomes part of the same file or a second T4-embeddable file (see questions).

### 5.4 Perfecting the interactive mode (backlog of ideas)

- Full line editing (Left/Right/Home/End/Delete, Ctrl+Left/Right word jumps), Ctrl+V paste.
- Fallback to plain `Console.ReadLine` when input is redirected or no console is attached.
- Exit code propagation for one-shot commands; `bool`/`int` return conventions.
- Named arguments and quoting, aliases, categories, hidden commands.
- Ctrl+C: cancel a running command instead of killing the process; second Ctrl+C exits.
- Help output with paging; `help <command>` as text command in addition to F1.
- Newtonsoft.Json instead of System.Text.Json for results and JSON parameters.
- Non-singleton instance API (singleton kept as convenience).

## 6. Open Questions

Each question carries a proposed default (assumption) until it is answered.

| # | Question | Options | Proposed default |
| --- | --- | --- | --- |
| Q1 | Which dependencies may `WindowsServiceAdapter.cs` rely on? | (a) `Microsoft.Extensions.Hosting.WindowsServices` everywhere, (b) only `System.ServiceProcess.ServiceController` with an own `ServiceBase` subclass, (c) hybrid | (c) Hybrid: the file needs only `System.ServiceProcess.ServiceController`; ASP consumers additionally call `AddWindowsService()` from their own package reference (no ASP/generic-host dependency inside the file). |
| Q2 | Install/uninstall mechanism? | `sc.exe`, `advapi32` P/Invoke, PowerShell `New-Service` | `sc.exe` (no P/Invoke, per user preference); registry read for `ImagePath` detection. |
| Q3 | How is `ConsoleAdapter` embedded? | same file, second file + own `.tt`, leading source stays in KVU | Second file `ConsoleAdapter.cs` + own `.tt` in the demo project (it is useful without services, too); KVU later consumes it from here. |
| Q4 | Does `AspNetCoreTemplate/Program.cs` get opt-in lines? | yes in the template, only documentation, separate ASP demo project | **Superseded by D1 (chapter 7.1):** a separate template project `WindowsServiceWithAspNetCoreTemplate`; `AspNetCoreTemplate` stays free of service code (the commented opt-in lines added during the first implementation are to be removed again). |
| Q5 | Is the "trick" from SmartCoreFx the one meant (mode decision before `ServiceBase.Run`, legacy via `Environment.UserInteractive`, new via `services.exe` parent check)? | yes, no (search again) | Yes. |
| Q6 | Command-line switch names (must not collide with ASP configuration args like `LaunchProfile=` or `--urls`)? | e.g. `InstallService [name] [displayName]`, `UninstallService [name]`, `--force` | **Decided (homogenized):** commands are PascalCase without dashes, like `Run` / `LaunchProfile=`: `InstallService`, `UninstallService`, `StartService`, `StopService`, `ServiceStatus`, `OpenFirewall`, `CloseFirewall` (case-insensitive; the old `--install-service` spelling is no longer accepted). Options keep the `--` prefix (`--force`, `--start`, `--start-type`, `--description`, `--no-firewall-rule`, `--elevate`, `--remove-ca`). Without a service name, `UninstallService` / `StartService` / `StopService` / `ServiceStatus` look up the services whose `ImagePath` points to the current EXE: exactly one match is used automatically; with several matches the candidate names are printed as ready-to-use commandlines and exit code 1 is returned. The Util additionally exposes the same commands interactively. |
| Q7 | Default service name and account? | name from assembly title/product, from EXE name; LocalSystem, virtual account `NT SERVICE\<name>` | Name = EXE file name without extension; account = LocalSystem; start type = `auto` (`delayed-auto` optional). |
| Q8 | Linux: only "never throw", or also systemd integration (`AddSystemd()`)? | no-op only, systemd too | No-op only in this epic; systemd as a later epic. |
| Q9 | Self-elevation (UAC `runas`) when install is started without admin rights? | yes, no (just report) | Report clearly and return a dedicated exit code; self-elevation optional behind `--elevate`. |
| Q10 | Should the foreground worker mode of the Util be a switch (e.g. `run`) or the default for non-interactive starts with redirected input? | explicit switch, auto | Explicit switch (`run`), to keep one-shot commands unambiguous. |
| Q11 | Own CA or plain self-signed server certificate? | own CA per machine, self-signed | **Decided:** own CA per machine (see 7.7). |
| Q12 | Name constraints on the generated CA? | on, off | **Decided:** always on (limits the damage of a leaked CA key to the own host names / IPs). |
| Q13 | Offer the public CA certificate for download (`/ca.crt`)? | file only, endpoint opt-in, endpoint always | **Decided:** file next to the EXE **and** endpoint `/ca.crt` always active when `AutoGenerate` is used (the CA certificate is public, it contains no secret). |
| Q14 | Firewall rule on service installation? | default on (`--no-firewall-rule`), default off (`--firewall-rule`) | **Decided:** default on, program-based rule, removed on uninstall. |
| Q15 | Key algorithm of the generated certificates? | ECDSA P-256, RSA 3072 | **Decided (delegated):** RSA 3072 for CA and server certificate - maximum client compatibility (older embedded clients, legacy TLS stacks, some Java/IoT clients lack ECDSA); the handshake cost is irrelevant for the expected load. |
| Q16 | Double-click without admin rights while `AutoGenerate` is configured? | fall back to `CurrentUser` store, HTTP only with hint | **Decided:** no certificate generation, HTTPS endpoints are skipped, HTTP endpoints only, plus a clear console/log hint ("run once elevated or install as service to generate the certificate"). An already existing certificate in `LocalMachine\My` is still used (reading needs no admin rights if the service account / user has key access). |

## 7. Target Design: Self-Hosting and Windows Service Hosting for ASP.NET Core

This chapter describes the design (implemented, see implementation state at the top) for running

### 7.1 Scope guard - the base template must not become an all-in-one monster

The base idea of `AspNetCoreTemplate` is a **lean, copyable ASP.NET Core Web API** (IIS or Kestrel, `LaunchProfile=`, branch-specific appsettings, CheapInitializer). Windows service hosting, firewall handling and certificate generation are relevant for a minority of consumers and bring Windows-only code, admin operations and security-sensitive logic.

**D1 (decision): service hosting for ASP.NET Core lives in a separate template project `dotnet/src/WindowsServiceWithAspNetCoreTemplate`.**

| Concern | Lives in | Reason |
| --- | --- | --- |
| ASP basics needed by *every* self-hosted EXE (content root next to the EXE, `LaunchProfile=`, branch config, loading a configured certificate) | `WebApiDependencies.CheapInitializer` (package) | Small, generic, no-op without configuration; also improves double-click hosting of the base template. |
| Making an EXE a Windows service (detection, install/uninstall, recovery, firewall rule, elevation, install hooks) | `WindowsServiceAdapter.cs` (single file, T4-embeddable) | No ASP dependency; shared by Util and ASP variants. |
| Interactive commands | `ConsoleAdapter.cs` (single file, T4-embeddable) | Util variant only. |
| Certificate generation (own CA, server certificate, export) | `SelfHostingCertificateGenerator.cs` (single file, T4-embeddable) in `WindowsServiceWithAspNetCoreTemplate` | Security-sensitive, Windows store based, needed only for self-hosted HTTPS without a real PKI. |
| Wire-up of all of the above | `WindowsServiceWithAspNetCoreTemplate/Program.cs` | Only place where the parts meet. |
| `AspNetCoreTemplate` | **unchanged** (except benefiting from the CheapInitializer improvements) | Keeps the base template lean. |

Rule of thumb for future features: if a feature needs admin rights, Windows-only APIs or creates machine state (services, firewall rules, certificates), it does **not** belong into `AspNetCoreTemplate`.

### 7.2 Choosing the hosting form

| Situation | Recommended hosting | Template |
| --- | --- | --- |
| IIS is present / required by operations, Windows authentication, shared port 443 with other sites | IIS + `web.config` (ANCM) | `AspNetCoreTemplate` |
| Developer machine, demos, quick tests | double-click / Visual Studio (Kestrel) | `AspNetCoreTemplate` |
| Unattended web server on Windows without IIS (appliance, edge server, customer machine) | Windows service (Kestrel) | `WindowsServiceWithAspNetCoreTemplate` |
| Background processing without HTTP on Windows | Windows service (workers) | `WindowsServiceTemplate` |
| Linux / container | Kestrel in foreground (Docker / systemd) | `AspNetCoreTemplate` (systemd: later epic) |
| Tool with commands, sometimes unattended | console + `run` mode, optionally service | `WindowsServiceTemplate` |

Behavior of the `WindowsServiceWithAspNetCoreTemplate` EXE per start context:

| Start context | Content root | URLs from | Certificate | Firewall |
| --- | --- | --- | --- | --- |
| Visual Studio (`dotnet run`, launch profile) | project dir (unchanged) | launch profile | dev certificate | none (localhost) |
| Double-click | EXE dir (7.4) | `Urls` / `Kestrel:Endpoints` in appsettings, else `http://localhost:5000` | from settings (7.7); `AutoGenerate` without admin rights and without existing certificate: HTTP only + hint (Q16) | Windows prompt appears only when listening on `*`; `OpenFirewall` as convenience |
| `TemplateWebApi.exe LaunchProfile=SelfHost` | EXE dir | launch profile `SelfHost` | from settings | as above |
| Windows service | EXE dir | args stored at install (e.g. `LaunchProfile=SelfHost`) or appsettings | from settings / generated at install | rule created at install |
| `InstallService ...` / `UninstallService` | n/a (exits before the host is built) | n/a | generated at install if configured | created / removed |
| IIS | site dir (unchanged) | IIS bindings | IIS bindings | IIS |
| Linux | EXE dir rule applies too | appsettings / env | from settings (file mode) | n/a |

### 7.3 Wire-up (walkthrough)

Implemented shape of `WindowsServiceWithAspNetCoreTemplate/Program.Main.cs` (order matters; the glue lives in the T4 single file `WindowsServiceAspNetCoreAdapter.cs`, the application half in the shared `Program.Configure.cs`):

```csharp
public static int Main(string[] args) {

  // admin commands (incl. certificate hooks) exit before anything ASP related is built; prints install hints otherwise
  if (WindowsServiceAspNetCoreAdapter.TryHandleServiceCommandlineArgs(args, out int serviceExitCode)) {
    return serviceExitCode;
  }

  // SmartStandardsSelfHosting.CreateSelfHostingBuilder (namespace Microsoft.AspNetCore.SelfHosting)
  // + AddWindowsService() + configured / auto-generated certificate
  WebApplicationBuilder builder = WindowsServiceAspNetCoreAdapter.CreateBuilder(args);

  OnConfigureServices(builder.Services, builder.Configuration);
  WebApplication app = builder.Build();
  WindowsServiceAspNetCoreAdapter.UseSelfHostingMiddlewares(app);
  OnRunApplication(app, ...);
  app.Run();
  return 0;
}
```

Notes:

- Service lifetime uses `Microsoft.Extensions.Hosting.WindowsServices` (`AddWindowsService()`), which maps SCM start/stop to `IHostApplicationLifetime`. This package reference lives **only** in the new template; `WindowsServiceAdapter.cs` stays ASP-free.
- `builder.Host.UseWindowsService()` must **not** be used with `WebApplicationBuilder` (it tries to change the content root after creation and throws) - the content root is handled in step 2.
- Everything ASP-specific (step 2-4) works on Linux unchanged; step 1 and 3 are no-ops there.

### 7.4 Working directory / content root

| Start context | Current directory | Effect without handling |
| --- | --- | --- |
| Visual Studio / `dotnet run` | project dir | fine |
| Double-click | EXE dir | fine |
| Shortcut, scheduled task, other shell dir | arbitrary | appsettings / wwwroot not found |
| Windows service | `C:\Windows\System32` | appsettings / wwwroot not found, relative log paths end up in System32 |
| IIS | site dir | fine |

Rule implemented in `CreateSelfHostingBuilder` (content root must be set **when creating** the builder via `WebApplicationOptions.ContentRootPath`):

1. `--contentRoot <dir>` given -> ASP default handling, nothing else happens.
2. `appsettings.json` exists in the current directory -> unchanged (VS, `dotnet run`, IIS).
3. else `appsettings.json` exists next to the EXE (`AppContext.BaseDirectory`) -> content root = EXE dir, and `Directory.SetCurrentDirectory(AppContext.BaseDirectory)` so that relative file paths of the application behave the same.
4. else -> unchanged.

No setting is offered for this, because settings cannot be read before the content root is known.

### 7.5 URLs and ports

installed via `InstallService LaunchProfile=SelfHost`. The adapter stores all unrecognized args in the service `ImagePath`.
- Persisted launch profile (ASP variant only): `ConfigureService LaunchProfile=<name>` writes the marker file `LaunchProfile.marker` next to the EXE (validated against `launchSettings.json`). Every start without explicit `LaunchProfile=` (double-click, Windows service) then uses this profile. Priority: explicit `LaunchProfile=<name>` > marker file > ASP.NET Core defaults. An explicit empty `LaunchProfile=` disables the marker for that start; `ConfigureService LaunchProfile=` deletes it; `ConfigureService` without argument prints the persisted and available profiles. The marker is ignored if `ASPNETCORE_URLS` is set (Visual Studio starts). A running service picks up changes after a restart.
- The interactive installation hints always show the launch profile directly in the `InstallService` example line (persisted profile, else `SelfHost`, else the first available profile) plus the matching `ConfigureService` line.
- Alternative for operations: `Urls` or `Kestrel:Endpoints` in `appsettings.<Environment>.json` (no reinstall needed for port changes).
- `localhost` bindings are not reachable from other machines; `*` is required for remote access (and triggers the firewall topic).
- To verify: `LaunchProfileHelper.TryFindLaunchSettingsFile` must find the file next to the EXE independent of the current directory (fix in CheapInitializer if not).

### 7.6 Firewall

| Case | Behavior |
| --- | --- |
| Listening only on `localhost` | nothing needed, no prompt |
| Double-click, listening on `*` | Windows shows its own "allow access" prompt once per EXE path; additionally `TemplateWebApi.exe OpenFirewall --elevate` creates the rule explicitly |
| `InstallService` | creates an inbound allow rule **per program** (`netsh advfirewall firewall add rule name="<serviceName>" dir=in action=allow program="<exe>" enable=yes`), so port changes need no rule changes; opt-out `--no-firewall-rule` |
| `UninstallService` | removes the rule by name |
| Domain policies (GPO) | may override local rules - report, do not fight |

No automatic elevation prompt on every double-click start (UAC on each start would be unacceptable).

### 7.7 Certificates

#### Decision table

| Situation | Mode | What happens |
| --- | --- | --- |
| Company PKI / purchased certificate available | `Store` or `File` | Kestrel loads it (thumbprint / subject from `LocalMachine\My`, or `.pfx` + password); nothing is generated |
| No PKI, browser users on a few machines | `AutoGenerate` (default for the new template) | own CA per machine + server certificate, CA exported for manual trust |
| HTTP only (reverse proxy terminates TLS, internal test) | `None` | no HTTPS endpoint |
| Development | (none) | ASP.NET Core dev certificate as usual |

Settings (all optional, section `SelfHosting:Certificate`):

```json
"SelfHosting": {
  "Certificate": {
    "Mode": "AutoGenerate",
    "StoreThumbprint": "",
    "FilePath": "",
    "FilePassword": "",
    "AdditionalHostNames": [ "myserver.mycompany.local" ],
    "CaName": "",
    "ServerCertificateValidityDays": 397,
    "ExportCaTo": ""
  }
}
```

If `Kestrel:Endpoints:*:Certificate` is configured explicitly, the ASP default wins and `SelfHosting:Certificate` is ignored.

#### Why an own CA

| Variant | Effort for browser users |
| --- | --- |
| self-signed server certificate | trust again after every renewal and every host name change |
| **own CA signing the server certificate** | trust the CA **once**; renewals and new host names are transparent |

#### Generation (`SelfHostingCertificateGenerator`, .NET built-in only: `CertificateRequest`, `X509Store`, `AsnWriter`)

- **CA:** one per machine and service name, RSA 3072 (Q15), validity 10 years,
- **Server certificate:** RSA 3072, signed by the CA, validity max. **397 days**
- **Renewal:** on every start (service or double-click) the server certificate is re-created when it expires within 30 days or the SAN set changed; the CA stays the same.
- **Export:** public CA certificate as `<serviceName>-RootCA.crt` next to the EXE (or `ExportCaTo`) and always served at `/ca.crt` (HTTP and HTTPS, anonymous, `Content-Type: application/x-x509-ca-cert`) while `AutoGenerate` is active (Q13).
- **Without admin rights** (double-click) and no existing certificate: nothing is generated, HTTPS endpoints are skipped, the application runs HTTP only and prints a hint (Q16). No fallback to `CurrentUser\My` (avoids a second CA users would have to trust).
- **Uninstall:** removes the server certificate; the CA stays unless `--remove-ca` is given (clients keep trusting after a reinstall).

#### Walkthrough: administrator (installation)

1. Configure `SelfHosting:Certificate:Mode = AutoGenerate` (and `AdditionalHostNames` for DNS aliases) in `appsettings.json`.
2. Elevated shell: `TemplateWebApi.exe InstallService LaunchProfile=SelfHost --start`.
3. Output shows the generated certificate, its host names and the path of `<serviceName>-RootCA.crt`.
4. Tell the users to download `http://<host>:<httpPort>/ca.crt` (or distribute the file via share / mail) - or roll it out via GPO to all domain clients (Computer Configuration -> Windows Settings -> Security Settings -> Public Key Policies -> Trusted Root Certification Authorities).

#### Walkthrough: browser user (trust the CA once)

| Client | Steps |
| --- | --- |
| Windows (Edge, Chrome) | double-click `.crt` -> "Install Certificate" -> "Current User" -> "Place all certificates in the following store" -> "Trusted Root Certification Authorities" -> confirm the security warning; restart the browser |
| Firefox | uses the Windows store when `security.enterprise_roots.enabled` is `true` (default on Windows in current versions); otherwise Settings -> Privacy & Security -> Certificates -> View Certificates -> Authorities -> Import |
| macOS | open `.crt` in Keychain Access -> System keychain -> certificate -> Trust -> "Always Trust" |
| Android / iOS | install as CA certificate / configuration profile; on iOS additionally enable full trust in Settings -> General -> About -> Certificate Trust Settings |

The URL must use a host name contained in the certificate (e.g. `https://myserver:5443`, not an unlisted alias).

#### Security notes

- Whoever holds the CA private key can impersonate any site for clients trusting the CA - therefore non-exportable key, name constraints, one CA per machine, never a shared CA.
- Users trust a CA, not a single site: the CA name should state its purpose (`<serviceName> on <machine> (local)`).

### 7.8 Installation walkthroughs

| Goal | Command (elevated or with `--elevate`) |
| --- | --- |
| Install and start ASP service | `TemplateWebApi.exe InstallService LaunchProfile=SelfHost --start` |
| Custom name and display name | `TemplateWebApi.exe InstallService MyApi "My API" LaunchProfile=SelfHost` |
| Persist the launch profile for all starts of the EXE | `TemplateWebApi.exe ConfigureService LaunchProfile=SelfHost` (empty value removes the marker file) |
| Delayed start, no firewall rule | `... InstallService --start-type delayed-auto --no-firewall-rule` |
| Replace a registration of another EXE | `... InstallService --force` |
| Update after deploying a new version | `StopService`, copy files, `StartService` (registration unchanged); re-run `InstallService` only for changed args |
| Start / stop (name resolved automatically if the EXE is installed only once) | `TemplateWebApi.exe StartService` / `TemplateWebApi.exe StopService [name]` |
| Status | `TemplateWebApi.exe ServiceStatus` |
| Uninstall | `TemplateWebApi.exe UninstallService` |
| Util worker as service | `TemplateWindowsService.exe InstallService --start` |

### 7.9 Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| Error 1053 on start | service lifetime not wired (`AddWindowsService()` missing) or startup > 30 s | wire-up per 7.3; move slow init after start |
| Service runs, appsettings ignored | content root = System32 | 7.4 |
| Reachable locally only | bound to `localhost` | 7.5 |
| Remote clients time out | firewall | 7.6 |
| Browser warning `NET::ERR_CERT_AUTHORITY_INVALID` | CA not trusted on the client | 7.7 browser walkthrough |
| Browser warning `NET::ERR_CERT_COMMON_NAME_INVALID` | host name not in SAN | `AdditionalHostNames`, restart service |
| Exit code 4 on install | old registration marked for deletion | close `services.msc` / Event Viewer, retry or reboot |
| Exit code 5 | no admin rights | elevated shell or `--elevate` |

### 7.10 Implementation backlog (in this order)

1. Remove the commented service opt-in lines from `AspNetCoreTemplate/Program.cs` again (D1).
2. CheapInitializer: `CreateSelfHostingBuilder(args)` (7.4, 7.5 incl. `launchSettings.json` lookup next to the EXE) and `UseConfiguredSelfHostingCertificate()` (modes `None`/`Store`/`File`, no-op without settings).
3. `WindowsServiceAdapter.cs`: `AdditionalInstallActions` / uninstall hook, firewall rule on install/uninstall, `--no-firewall-rule`, `OpenFirewall`.
4. New project `WindowsServiceWithAspNetCoreTemplate` (copy of the ASP template's structure, links `WindowsServiceAdapter.cs`, references `Microsoft.Extensions.Hosting.WindowsServices`, launch profile `SelfHost`).
5. `SelfHostingCertificateGenerator.cs` + `.tt` (mode `AutoGenerate`, 7.7) in the new project.
6. Manual verification on a test machine: install, start, remote access via HTTPS without warning after trusting the CA, renewal, uninstall.

## 8. Decision Basis: Hosting Dimension vs. Command Dimension (ConsoleAdapter and UJMW)

Status: **decided (D2, see 8.7)** - this chapter collects the findings that were needed to decide how `ConsoleAdapter` and `UJMW.CommandLineFacade` relate to each other inside the templates.

### 8.1 Two orthogonal dimensions

An executable built from these templates has to answer two questions that are **independent of each other**:

| Dimension | Question | Possible answers | Typical artifacts |
| --- | --- | --- | --- |
| Hosting dimension (*how does the EXE live?*) | Is the process hosted by the SCM or started directly? | Windows service **or** directly started EXE (double-click, console, script) | `WindowsServiceAdapter.cs`, `Run` mode, `WorkerThreadHost` |
| Command dimension (*what does the EXE offer?*) | Does the EXE offer callable commands/services? | yes (= it is a *utility*) or no (pure worker/host) | registered command/service classes (e.g. `DemoCommands`) |

Findings:

- Inside the **hosting dimension** the forms are effectively mutually exclusive: once the EXE runs as an installed service, the interactive console is of no use for that process.
- The **command dimension** is a different axis: the statement "I am a utility that offers commands" is valid regardless of the hosting form.
- `WindowsServiceTemplate` is "neither fish nor fowl": it combines a service (hosting dimension) with commands (command dimension). This is legitimate, because the interactive mode makes sense for **both** EXE forms (direct start for diagnosis/administration of a service EXE, as well as for a pure utility).

### 8.2 Two access channels to the same commands

If an EXE offers commands, there are two consumers of these commands:

| Channel | Consumer | Transport | Value binding |
| --- | --- | --- | --- |
| `ConsoleAdapter` (interactive / one-shot args / scripted stdin) | humans (and simple scripts) | typed text lines, line editor, F1/TAB/history | text tokens (positional / `name=value`) -> parameter types, JSON only for complex values |
| `UJMW.CommandLineFacade` | machines (other programs, UJMW clients) | stdin/stdout protocol, handshake `UJMW? #INFO` | JSON arguments, JSON results, `#taskId` correlation |

Principle derived from this: **every EXE that offers commands should also be addressable via UJMW.** The UJMW dependency is therefore justified by the command dimension, not by the hosting dimension. `ConsoleAdapter` itself stays **UJMW-agnostic**; the coexistence is solved by the keyword + lambda pass-through (`RegisterPassThroughKeyword`), which hands the raw first line, stdin reader and stdout writer over to the UJMW facade.

### 8.3 Observed weakness in the current wire-up

`Program.cs` of `WindowsServiceTemplate` registers the same command class twice:

- `OnRegisterConsoleCommands()` -> `consoleAdapter.RegisterInvokationTarget(new DemoCommands())`
- `OnRegisterUjmwServices()` -> `CommandLineWrapper.RegisterService<DemoCommands>(() => new DemoCommands())`

Consequences: the two channels can drift apart (a command is forgotten on one side), and two independent invocation/binding engines exist side by side.

### 8.4 Options

| # | Option | ConsoleAdapter standalone (console only, no UJMW)? | Effort / risk | Assessment |
| --- | --- | --- | --- | --- |
| O1 | Status quo: two registrations, two engines | yes | none | drift risk, duplicate wire-up in every application |
| O2 | **Single registration** in `Program.cs` (one list of command targets); `Program.Main.cs` feeds the same targets into `ConsoleAdapter` **and** UJMW | yes | small, only `Program.cs` / `Program.Main.cs` | removes the drift; both engines remain |
| O3 | `ConsoleAdapter` becomes pure UI + text parser; invocation is delegated through an abstraction (invoker delegate/interface) with the current reflection invoker as built-in default; the host may plug in a UJMW-based invoker | yes (default invoker) | medium, API change of the T4 single file | one invocation truth possible, but more indirection |
| O4 | `ConsoleAdapter` invokes exclusively through UJMW | **no** | medium | violates the UJMW-agnostic principle; breaks console-only consumers - rejected |

### 8.5 Considerations for the decision

- The **shared truth** that matters is the *command contract* (which targets/methods are exposed), not the invocation mechanics. `MethodInfo.Invoke` itself is trivial; the real logic lives in the **binding**, and that binding is inherently channel specific (text tokens for humans vs. JSON for machines).
- Delegating the console invocation to UJMW (O3/O4) would only unify the binding if the console first converted its tokens into JSON - this changes the human-facing semantics (e.g. `loud=yes`, positional values) and couples the console to the UJMW result format.
- The UJMW facade currently works on the global `Console` streams and writes its results itself; it does not return result objects to a caller. Using it as an in-process invoker for the console would need additional UJMW API.
- Console-only consumers (utilities without any machine interface) must keep working without the UJMW package; therefore any option must keep a built-in invocation path inside `ConsoleAdapter`.

### 8.6 Proposed default (superseded by 8.7)

O2 now (single registration, both channels fed from it, `ConsoleAdapter` unchanged and standalone). O3 only if a real need for a single invocation/binding engine shows up later.

### 8.7 Decision D2: keep the registrations separate (O1, made explicit)

**D2: the console channel and the UJMW channel keep separate registrations.** The double registration observed in 8.3 is not treated as a weakness but as an **intended, explicit overlap**.

Rationale: as in any real design, *UI use cases* (what a human operator should be able to do interactively) and the *API* (what other programs may call) are different contracts. They may overlap, but they do not have to - a command may be useful for humans only (diagnosis, installation helpers), or an API method may be unsuitable for interactive use (JSON-heavy signatures, machine-only workflows). A single automatic registration (O2) would silently couple both contracts.

Consequences:

- `Program.cs` keeps `OnRegisterConsoleCommands()` (UI use cases) and `OnRegisterUjmwServices()` (API) as two separate, application-specific wire-ups.
- Where both channels expose the same class (as `DemoCommands` in the template), this overlap is a deliberate, visible decision of the application - not an automatism.
- `ConsoleAdapter` keeps its own built-in reflection invocation and stays usable without UJMW; the coexistence remains limited to the keyword + lambda pass-through.
- O2 and O3 are not pursued; O4 stays rejected.

