# Copilot Instructions

## General Guidelines
- Do not use the PowerShell terminal tool in this Visual Studio agent environment (it hangs); use file/search/build/test tools instead.

## Project Guidelines
- When the user approves proposed unit tests, place them in a separate MSTest project under dotnet/test that links single-file (T4-embeddable) components instead of changing their visibility.
- Template projects in SmartStandards.AspNetCoreTemplate must stay templates: never paste larger generic logic into Program.cs. Generic code belongs either in the CheapInitializer (NuGet) or in the few T4-updatable single files. Program.Main.cs = minimal base model with calls to helpers; Program.cs (or Program.Configure.cs when in a shared project) = application-specific wireups.

## API and UI Use Cases
- Console commands (UI use cases) and UJMW services (API) are registered separately on purpose; overlaps between UI use cases and API must be declared explicitly, never derived automatically from a single registration.

## Architectural Principles
- Every executable that offers commands (utility dimension) should also be addressable via UJMW (UJMW.CommandLineFacade); this is orthogonal to being a Windows service. 
- Interactive console mode makes sense for both service and utility EXE forms. 
- ConsoleAdapter itself stays UJMW-agnostic (keyword + lambda pass-through).