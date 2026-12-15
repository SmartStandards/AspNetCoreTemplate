# Copilot Instructions

## Project Guidelines
- When the user approves proposed unit tests, place them in a separate MSTest project under dotnet/test that links single-file (T4-embeddable) components instead of changing their visibility.
- Template projects in SmartStandards.AspNetCoreTemplate must stay templates: never paste larger generic logic into Program.cs. Generic code belongs either in the CheapInitializer (NuGet) or in the few T4-updatable single files. Program.Main.cs = minimal base model with calls to helpers; Program.cs (or Program.Configure.cs when in a shared project) = application-specific wireups.