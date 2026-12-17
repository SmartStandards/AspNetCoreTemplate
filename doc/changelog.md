# Change log
This files contains a version history including all changes relevant for semantic Versioning...

*(it is automatically maintained using the ['KornSW-VersioningUtil'](https://github.com/KornSW/VersioningUtil))*

## Upcoming Changes

 * **new Feature**: setting `ProdMode` is the explicit SmartStandards replacement for `IsDevelopment()` (which cannot express a 1:n relation between environments and "development"): `config.IsProdMode(environment)` - an explicit setting wins; if missing, the well-known non-prod environments `Development`, `Dev`, `Local`, `Internal`, `Private` (case-insensitive) result in `false`, every other environment in `true`
 * **new Feature**: `app.UseDeveloperExceptionPageUnlessProdMode(config)` (idempotent) - now called by the canonical `Program.Main` of the templates directly after `Build()`; the `SmartStandardsCheapInitializer` calls it as well (no-op if already applied) and uses `IsProdMode` instead of `IsDevelopment()`
 * **behavior change** (CheapInitializer): a missing `ProdMode` setting no longer means "developer exception page on" in every environment - it is now derived from the environment name (missing setting + environment `Production` = no developer exception page)
 * **new Feature**: guard - `ProdMode = true` together with the environment `Development` (`IsDevelopment()`) throws at startup (set `ProdMode` to `false` there, never `true` in `appsettings.Development.json`, or fix the environment name)
 * **new Feature**: `builder.ApplyDevelopmentDefaultsUnlessProdMode()` - applies the builder-phase defaults ASP.NET Core binds to `Development` (DI validation `ValidateScopes`/`ValidateOnBuild`, user secrets, static web assets) to every environment with `ProdMode = false`; called by the canonical `Program.Main` and by `SmartStandardsSelfHosting.CreateSelfHostingBuilder` (**behavior change**: `Private`/`Internal` hosts now fail at `Build()` on unresolvable DI registrations)
 * templates: launch profiles follow the exposure levels `Private` / `Internal` (was `Local` / `Infra`), appsettings files renamed accordingly
 * initial commit
