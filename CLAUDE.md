# TenantLens

Windows desktop app that lets Microsoft 365 tenant admins look up tenant data (email search, Intune assignments, SharePoint access) through Microsoft Graph.

## Tech stack
- C# (`LangVersion` latest, nullable enabled) on .NET 8, SDK pinned to `8.0.428` in `global.json`
- WinUI 3 / Windows App SDK 1.8, unpackaged (`WindowsPackageType=None`), `win-x64` only
- MSAL (`Microsoft.Identity.Client`) for app-only certificate auth; no client secret, no user sign-in
- Graph is called with raw `HttpClient` plus `System.Text.Json`; there is no Graph SDK
- Graph **beta** used for intune functionality (`https://graph.microsoft.com/beta/`)

## Structure
- Root: `App.xaml`, `MainWindow.xaml(.cs)` (all tabs), `SettingsDialog.xaml(.cs)`, `SortableResults.cs`, `SingleFileSupport.cs`
- `Models/`: result row types (`SearchResultItem`, `IntuneAssignmentItem`, `SharePointAccessItem`)
- `Services/`: auth, Graph searches, `AppConfig`, `XlsxWriter` (Excel export), `InputText`, `AccessMatcher`
- `Assets/`: icon and logo; `docs/`: Entra setup guide and README images
- `dist/`, `bin/`, `obj/`: build output (gitignored)

## Commands
- Restore: `dotnet restore`
- Build: `dotnet build`
- Run: `dotnet run`
- Release single-file exe: `./build-small.ps1` (writes `dist\TenantLens\TenantLens.exe`)
- Update a package: change its exact `[x.y.z]` version in `TenantLens.csproj`, then `dotnet restore --force-evaluate`
- No test project, linter or formatter config exists

## Dependencies and lock files
- Package versions are pinned exactly and locked with `RestorePackagesWithLockFile`
- `packages.lock.json` is for normal builds. `packages.publish.lock.json` is for trimmed or single-file builds (used by `build-small.ps1`, which restores in locked mode)
- After changing packages, regenerate both lock files

## Code style (from existing code)
- File-scoped namespaces (`namespace TenantLens.Services;`), explicit `using` lines
- 4-space indent, Allman braces, braces even on single-line `if`
- `sealed` classes and `sealed record` types by default; `private const` for endpoints and limits
- `PascalCase` for constants and static readonly fields
- `/// <summary>` on public types and members that need explanation; comments explain *why* in plain sentences
- In `Services/`, catch only specific exceptions with filters: `catch (Exception ex) when (ex is IOException or ...)`; a bare `catch` is only for cleanup followed by `throw;`
- UI event handlers in `MainWindow` catch all exceptions and show the message, because an unhandled one closes the app
- Async Graph calls take a `CancellationToken`; when one area fails, record a warning and keep the other results

## Security constraints
- Never save the certificate password or any secret. Settings live in `%LOCALAPPDATA%\TenantLens\config.json` (tenant ID, client ID, cert path, theme)
- `error.log` must contain only the error and stack location, never search results or credentials
- Excel export writes every cell as text so nothing runs as a formula
- Graph permissions are read-only application permissions; see `docs/entra-setup.md`

## Commits
- Imperative, sentence-case subject with no prefix or trailing period, e.g. `Add SharePoint access search, settings, export and a single-file build`
- Branch: `master`
