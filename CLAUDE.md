# TenantLens

Windows desktop app that lets Microsoft 365 tenant admins look up tenant data (Email hunt, Intune assignments, SharePoint access, Cleanup report, Health check, User checker) through Microsoft Graph.

## Tech stack
- C# (`LangVersion` latest, nullable enabled) on .NET 10, SDK pinned to `10.0.405` in `global.json`
- WinUI 3 / Windows App SDK 2.7, unpackaged (`WindowsPackageType=None`), `win-x64` only
- MSAL (`Microsoft.Identity.Client`) for app-only certificate auth; no client secret, no user sign-in
- Graph is called with raw `HttpClient` plus `System.Text.Json`; there is no Graph SDK
- Graph **beta** used for intune functionality (`https://graph.microsoft.com/beta/`)

## Structure
- Root: `App.xaml(.cs)` (startup, Windows App Runtime base directory for the single-file exe, crash log), `app.manifest`, build files
- `Views/`: `MainWindow` (all tabs) and `SettingsDialog`; namespace `TenantLens.Views`
- `Controls/`: `SortableResults` (sortable, resizable result tables), `ColumnResizeHandle`, `MenuTheme`, `ProductPicker`, `ResultIconConverter`; one class per file
- `Models/`: result row types (`SearchResultItem`, `IntuneAssignmentItem`, `SharePointAccessItem`, `CleanupItem`, `HealthCheckItem`)
- `Services/`: auth, Graph searches (`GraphReader` holds the shared paging and retry code), `HealthCheckService` (one partial file per area), `UserCheckService`, `CheckHelpers` (shared by both), `Products` (products the tenant uses, and the permissions each needs), `DnsLookup`, `AppConfig`, `XlsxWriter` (Excel export), `InputText`, `AccessMatcher`
- `Assets/`: icon and logo; `docs/`: features, project principles, project structure, Entra setup guide and README images
- `tests/`: xUnit tests (`TenantLens.Tests.csproj`); `Fakes/FakeGraph.cs` stands in for Graph and SharePoint
- `dist/`, `bin/`, `obj/`, `TestResults/`: build and test output (gitignored)

## Commands
- Restore: `dotnet restore`
- Build: `dotnet build`
- Run: `dotnet run`
- Release single-file exe: `./build.ps1` (writes `dist\TenantLens\TenantLens.exe`)
- Update a package: change its exact `[x.y.z]` version in `TenantLens.csproj`, then `dotnet restore --force-evaluate`
- Test all: `dotnet test tests`
- Test one class or test: `dotnet test tests --filter "FullyQualifiedName~InputTextTests"`
- No linter or formatter config exists
- CI: `.github/workflows/sonar.yml` runs the tests with coverage, then SonarQube Cloud analysis, on every push to `master` and on pull requests

## Tests
- The test project compiles `Services/` and `Models/` directly (no WinUI), so code there must not use WinUI types
- SonarQube requires 80% coverage of new code in `Services/` and `Models/`; `Views/`, `Controls/` and `App.xaml.cs` are excluded from coverage
- A service that calls Graph or SharePoint takes an optional `HttpClient`, so tests can pass one built on `FakeGraph`
- Tests never touch real user files: use `TempFolder`, and the `AppConfig.Load(path)` / `Save(path)` overloads
- The test project has its own `packages.lock.json`

## Dependencies and lock files
- Package versions are pinned exactly and locked with `RestorePackagesWithLockFile`
- One `packages.lock.json` serves every app build: `EnableTrimAnalyzer` makes normal builds restore the trimming package too, so they match `build.ps1` (which restores in locked mode)
- After changing packages, run `dotnet restore --force-evaluate` for the app and for the test project
- `build.ps1` packs only the libraries its trimmed build keeps (`UseTrimmedLibraries` in the csproj): `WinRT.Runtime` stays untrimmed, `Microsoft.InteractiveExperiences.Projection` is forced trimmable; after a package update, check the exe size and run the app

## Code style (from existing code)
- File-scoped namespaces (`namespace TenantLens.Services;`), explicit `using` lines
- 4-space indent, Allman braces, braces even on single-line `if`
- `sealed` classes and `sealed record` types by default; `private const` for endpoints and limits
- `PascalCase` for constants and static readonly fields
- `/// <summary>` on public types and members that need explanation; comments explain *why* in plain sentences
- In `Services/`, catch only specific exceptions with filters: `catch (Exception ex) when (ex is IOException or ...)`; a bare `catch` is only for cleanup followed by `throw;`
- UI event handlers in `MainWindow` catch all exceptions and show the message, because an unhandled one closes the app
- Async Graph calls take a `CancellationToken`; when one area fails, record a warning and keep the other results

## Project principles (full text in `docs/project-principles.md`; every change must follow them)
- Features cover what the Microsoft admin centers make hard or impossible; users are experienced tenant admins
- Read-only: only GET requests to Graph, SharePoint, and the Defender for Endpoint API (a `$batch` POST may hold only GETs), only `*.Read*` permissions, never `Write`. The health check also reads public DNS records of the tenant domains
- When there are several ways to do something, use the most secure: certificate or delegated auth, never client secrets
- Least privilege: a feature adds only the permissions it needs, and `docs/entra-setup.md` lists each one and why. A check that needs a product is listed in that product's table (`HealthCheckService.Products.cs`, `UserCheckService.Requires`), and its permission goes in `Products.PermissionsFor`
- Tenant-side setup steps go in `docs/entra-setup.md`, always describing the most secure option
- Tenant data stays on the user's machine and is never sent to third-party services
- Runs on Windows 10 1809 (build 17763) and later: keep `TargetPlatformMinVersion` at `10.0.17763.0`

## Security constraints
- Never save the certificate password or any secret. Settings live in `%LOCALAPPDATA%\TenantLens\config.json` (tenant ID, client ID, cert path, theme, products)
- `error.log` must contain only the error and stack location, never search results or credentials
- Excel export writes every cell as text so nothing runs as a formula; exports hold tenant data, so the app and docs warn users to store and share them with care

## Commits
- Imperative, sentence-case subject with no prefix or trailing period, e.g. `Add SharePoint access search, settings, export and a single-file build`
- Branch: `master`
