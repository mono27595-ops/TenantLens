# TenantLens

Windows desktop app that lets Microsoft 365 tenant admins look up tenant data (Email hunt, Intune assignments, SharePoint access, SharePoint storage, Cleanup report, User requests, Tenant check, User checker) through Microsoft Graph, the SharePoint REST API, the Defender for Endpoint API and public DNS.

## Tech stack
- C# (`LangVersion` latest, nullable enabled) on .NET 10, SDK pinned to `10.0.405` in `global.json`
- WinUI 3 / Windows App SDK 2.7, unpackaged (`WindowsPackageType=None`), `win-x64` only
- MSAL (`Microsoft.Identity.Client`) for app-only certificate auth; no client secret, no user sign-in. The certificate comes only from the current user's Windows store, with its key in the TPM (recommended) or kept by the Windows Hello key provider (no password, no `.pfx` files, no unprotected software keys)
- Graph is called with raw `HttpClient` plus `System.Text.Json`; there is no Graph SDK
- Graph **beta** (`https://graph.microsoft.com/beta/`) is used by the Intune assignments tab, the Tenant check and the User checker
- Windows App SDK stays at the runtime version winget offers (`winget install -e --id Microsoft.WindowsAppRuntime.2`); a newer one stops the app from starting on machines set up from the README

## Structure
- Root: `global.json` (stays here so every `dotnet` command finds it), `PRIVACY.md`, `THIRD-PARTY-NOTICES.md`, `licenses/` (licence texts of bundled components), `src/`, `tests/`, `docs/`
- `src/TenantLens/`: the app project: `TenantLens.csproj`, its `packages.lock.json`, `build.ps1`, `App.xaml(.cs)` (startup, Windows App Runtime base directory for the single-file exe, crash log), `app.manifest`, and the folders below
- `Views/`: `MainWindow` (all tabs) and `SettingsDialog`; namespace `TenantLens.Views`
- `Controls/`: `SortableResults` (sortable, resizable result tables), `ColumnResizeHandle`, `MenuTheme`, `ProductPicker`, `ResultIconConverter`; one class per file
- `Models/`: result row types (`SearchResultItem`, `IntuneAssignmentItem`, `SharePointAccessItem`, `SharePointFolderItem`, `CleanupItem`, `RequestItem`, `HealthCheckItem`)
- `Services/`: auth, Graph searches (`GraphReader` holds the shared paging and retry code), `RequestsService` (User requests), `SharePointStorageService` (SharePoint storage), `HealthCheckService` (the Tenant check tab, which was called Health check; one partial file per area), `UserCheckService`, `CheckHelpers` (shared by both), `Products` (products the tenant uses, and the permissions each needs), `DnsLookup`, `AppConfig`, `XlsxWriter` (Excel export), `InputText`, `AccessMatcher`
- `Assets/`: icon and logo; `docs/`: features, project principles, project structure, Entra setup guide and README images
- `tests/`: xUnit tests (`TenantLens.Tests.csproj`); `Fakes/FakeGraph.cs` stands in for Graph and SharePoint
- `dist/` and `TestResults/` (root), `bin/` and `obj/` (in each project): build and test output (gitignored)

## Commands
- Restore: `dotnet restore src/TenantLens`
- Build: `dotnet build src/TenantLens`
- Run: `dotnet run --project src/TenantLens`
- Release single-file exe: `./src/TenantLens/build.ps1` (writes `dist\TenantLens\TenantLens.exe`)
- Update a package: change its exact `[x.y.z]` version in `src/TenantLens/TenantLens.csproj`, then `dotnet restore src/TenantLens --force-evaluate`
- Test all: `dotnet test tests`
- Test one class or test: `dotnet test tests --filter "FullyQualifiedName~InputTextTests"`
- No linter or formatter config exists
- CI: `.github/workflows/sonar.yml` runs the tests on pull requests (GitHub-hosted), and on every push to `master` the tests with coverage and the analysis on the self-hosted SonarQube server, through a self-hosted Windows runner on the local network. Pull requests never run on the self-hosted runner: the repository is public

## Tests
- The test project compiles `Services/` and `Models/` directly (no WinUI), so code there must not use WinUI types
- SonarQube requires 80% coverage of new code in `Services/` and `Models/`; `Views/`, `Controls/` and `App.xaml.cs` are excluded from coverage
- A service that calls Graph or SharePoint takes an optional `HttpClient`, so tests can pass one built on `FakeGraph`
- Tests never touch real user files: use `TempFolder`, and the `AppConfig.Load(path)` / `Save(path)` overloads

## Dependencies and lock files
- Package versions are pinned exactly and locked with `RestorePackagesWithLockFile`
- One `packages.lock.json` serves every app build: `EnableTrimAnalyzer` makes normal builds restore the trimming package too, so they match `build.ps1` (which restores in locked mode)
- After changing packages, run `dotnet restore --force-evaluate` for the app and for the test project (it has its own `packages.lock.json`)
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
- Each service calls `ct.ThrowIfCancellationRequested()` before a request: on .NET 10 `HttpClient` no longer checks the token before the handler, so Stop would not work otherwise
- New Graph calls go through `GraphReader` (paging, retry on 429, host check, client headers), not a raw `HttpClient`
- Health and user checks run through `CheckHelpers.RunCheckAsync`, which turns a missing permission, missing licence, missing setup or throttling into an n/a row with a short reason; never an alert
- Theme-dependent brushes go in `App.xaml` styles (`SecondaryTextStyle`, `CardStyle`, `ErrorTextStyle`); a brush looked up in code does not follow the theme chosen in Settings

## Project principles (full text in `docs/project-principles.md`; every change must follow them)
- Features cover what admin panels make inconvenient or impossible; users are experienced tenant admins
- Read-only: only GET requests to Graph, SharePoint, and the Defender for Endpoint API (a `$batch` POST may hold only GETs), only `*.Read*` permissions, never `Write`. The tenant check also reads public DNS records of the tenant domains
- When there are several ways to do something, use the most secure: certificate auth, never client secrets or plain-text credentials
- Least privilege: a feature adds only the permissions it needs, and `docs/entra-setup.md` lists each one and why. A check that needs a product is listed in that product's table (`HealthCheckService.Products.cs`, `UserCheckService.Requires`), and its permission goes in `Products.PermissionsFor`
- Tenant-side setup steps go in `docs/entra-setup.md`, step by step
- Data stays on the user's machine and is never sent to third-party services
- Exchange Online, Security & Compliance and Teams PowerShell are not used: their REST endpoints are undocumented POST calls, which the read-only rule excludes
- Requires Windows 10 1809 (build 17763) or later: keep `TargetPlatformMinVersion` at `10.0.17763.0`
- Requires a certificate whose key is in a TPM 2.0 or kept by Windows Hello, and Windows Hello set up for the Windows account that runs the app

## Security constraints
- Never save a password or any other secret. Settings live in `%LOCALAPPDATA%\TenantLens\config.json` (tenant ID, client ID, cert thumbprint, theme, products, secure mode)
- Before signing in with a TPM key, `MainWindow.VerifyWithWindowsHelloAsync` asks for Windows Hello (`UserConsentVerifier`) and does not connect without it; a Windows Hello key prompts by itself, so it gets no second prompt. This code is in `Views/` because the test project builds `Services/` without the Windows APIs
- Secure mode (the default; no Connect button): every query that connects calls `QueryStarted()` after `EnsureConnectedAsync` and `QueryEnded()` in its `finally`, so the connection ends after the last running query
- `error.log` (written by `CrashReport`) holds only each error's type, HResult and stack trace: never its message, which can quote tenant data, nor search results or credentials
- Excel export writes every cell as text so nothing runs as a formula; exports hold tenant data, so the app and docs warn users to store and share them with care

## Docs and manual testing
- A change to a feature updates `docs/features.md`, `docs/entra-setup.md` (permissions and setup steps), `docs/project-structure.md` and the README in the same change; a new or changed bundled package or network endpoint also updates `THIRD-PARTY-NOTICES.md` or `PRIVACY.md`
- Before running the app to test first-start or settings flows, back up `%LOCALAPPDATA%\TenantLens\config.json`, and restore it afterwards

## Commits
- Commit and push only when asked
- Imperative, sentence-case subject with no prefix or trailing period, e.g. `Add SharePoint access search, settings, export and a single-file build`
- Branch: `master`
