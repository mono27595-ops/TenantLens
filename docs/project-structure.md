# Project structure

Tenant Lens is one WinUI 3 desktop project (`src/TenantLens/TenantLens.csproj`) with an xUnit test project in `tests/`. The window and controls sit in `Views/` and `Controls/`. Everything that talks to Microsoft Graph and SharePoint, or reads and writes files, sits in `Services/` and `Models/`, which use no WinUI types, so the tests can compile them on their own.

```
TenantLens/
├── src/TenantLens/              The app project
│   ├── App.xaml, App.xaml.cs    Startup: points the Windows App Runtime to the single-file .exe's
│   │                            unpacked files, opens the main window, writes error.log on a crash
│   ├── app.manifest             Windows versions supported and per-monitor DPI awareness
│   ├── TenantLens.csproj        Project settings and exact package versions
│   ├── packages.lock.json       Every package version and hash, for all app builds
│   ├── build.ps1                Release build: dist\TenantLens\TenantLens.exe
│   ├── Views/                   Windows and dialogs
│   ├── Controls/                Reusable UI pieces
│   ├── Models/                  Result rows shown in the tables
│   ├── Services/                Sign-in, Graph and SharePoint queries, settings, Excel export
│   └── Assets/                  App icon and logo
├── tests/                       Unit tests for Services/ and Models/
├── docs/                        Documentation and README images
├── licenses/                    Licence and notice texts of bundled components
├── global.json                  .NET SDK version used to build (at the root, so every dotnet command finds it)
├── PRIVACY.md                   What the app stores and which services it connects to
├── THIRD-PARTY-NOTICES.md       Components the app uses and their licences
├── .gitlab-ci.yml               Tests and SonarQube analysis on the local GitLab server
└── .github/workflows/tests.yml  Tests on every push to master and on pull requests
```

## Views

| File | Purpose |
| --- | --- |
| `MainWindow.xaml(.cs)` | The main window with the Email hunt, Intune assignments, SharePoint access, SharePoint storage, Cleanup report, User requests, Tenant check and User checker tabs, the title bar buttons (Settings, About, and Connect when Stay connected is chosen instead of secure mode), connecting (with the Windows Hello prompt before a TPM key is used) and Excel export. |
| `SettingsDialog.xaml(.cs)` | Tenant ID, Client ID, certificate (from the Windows store, key in the TPM or kept by Windows Hello), secure mode, products and theme. |

## Controls

| File | Purpose |
| --- | --- |
| `SortableResults.cs` | Result table whose column headers sort it, by text or, for sizes, by number; new rows go straight to their sorted place. |
| `ColumnResizeHandle.cs` | The handle between two column headers that changes a column's width. |
| `MenuTheme.cs` | Gives menus and flyouts the theme of the element they open from. |
| `ProductPicker.cs` | The product checkboxes shown at the first start and in Settings. |
| `ResultIconConverter.cs` | Shows the Pass, Issue or n/a icon in the Tenant check and User checker tables. |

## Models

| File | Purpose |
| --- | --- |
| `SearchResultItem.cs` | A row of the Email hunt results. |
| `IntuneAssignmentItem.cs` | A row of the Intune assignments results. |
| `SharePointAccessItem.cs` | A row of the SharePoint access results. |
| `SharePointFolderItem.cs` | A row of the SharePoint storage results: a folder, where it is and its size. |
| `CleanupItem.cs` | A row of the Cleanup report results. |
| `RequestItem.cs` | A row of the User requests results. |
| `HealthCheckItem.cs` | A row of the Tenant check and User checker results. |

## Services

| File | Purpose |
| --- | --- |
| `AppOnlyAuthService.cs` | Signs in as the application with the certificate (MSAL) and gives tokens for Graph and SharePoint. Lists and opens certificates of the Windows store whose key is in the TPM or kept by Windows Hello. |
| `GraphSearchService.cs` | Email hunt: users and groups that use an address. |
| `IntuneAssignmentService.cs` | Intune assignments: finds the group, then reads each Intune area (Graph beta). |
| `SharePointStorageService.cs` | SharePoint storage: finds the largest folders across all sites, opening only folders that reach the minimum size. |
| `SharePointAccessService.cs` | SharePoint access: goes through sites, libraries, folders and files and checks their permissions. |
| `CleanupService.cs` | Cleanup report: lists inactive users and devices, and empty groups. |
| `RequestsService.cs` | User requests: app consent requests, reported emails and access package requests. |
| `HealthCheckService*.cs` | Tenant check (named Health check in the code), one file per area: connectors, identity, applications, Intune, Defender, email DNS, SharePoint, licensing and service, and recommendations from Microsoft's own panels. `HealthCheckService.Policies.cs` holds the Conditional Access, default permission and cross-tenant checks, and finds admins through groups. `HealthCheckService.Products.cs` lists which products each check needs. |
| `UserCheckService.cs` | User checker: the account, sign-ins and Intune devices of one person. `UserCheckService.Security.cs` adds mail trace, incidents, eDiscovery holds and Defender for Endpoint checks; `UserCheckService.Access.cs` adds admin roles, security info changes, inbox rules, consented apps, new countries and OneDrive storage. |
| `CrashReport.cs` | The text written to error.log when the app crashes: error types and code locations, never messages. |
| `Products.cs` | The products the tenant uses, and the least-privileged permissions each needs. |
| `CheckHelpers.cs` | Shared by the tenant check and user checker: running one check, and reading API answers. |
| `DnsLookup.cs` | Looks up SPF, DMARC and DKIM records through the Windows DNS resolver. |
| `GraphReader.cs` | Reads Microsoft Graph and the Defender for Endpoint API for every tab except SharePoint access, which has its own retry for SharePoint and `$batch`: follows next pages on Graph only, retries throttled requests. |
| `AccessMatcher.cs` | Decides whether a SharePoint permission applies to the person, and how. |
| `InputText.cs` | Cleans and checks typed or pasted values before they are used in a query. |
| `AppConfig.cs` | Saves and loads the settings in `%LOCALAPPDATA%\TenantLens\config.json`: IDs, certificate thumbprint, theme, products and secure mode. |
| `XlsxWriter.cs` | Writes results to an `.xlsx` file, every cell as text. |

## Docs

| File | Purpose |
| --- | --- |
| `features.md` | What each tab does, what it reads, why it needs each permission, what its results mean and its limits. |
| `entra-setup.md` | Tenant setup: app registration, certificate, and the permissions each tab needs. |
| `project-principles.md` | The rules every change follows: read-only, least privilege, no secrets, data stays local. |
| `project-structure.md` | This file. |
| `images/` | README banners for light and dark themes, and `screenshots/` of the tabs with sample data. |

## Tests

| File | Purpose |
| --- | --- |
| `TenantLens.Tests.csproj` | Compiles `src/TenantLens/Services/` and `src/TenantLens/Models/` directly, without WinUI. Has its own `packages.lock.json`. |
| `*Tests.cs` | One test class per service, and one for the helpers the checks share. |
| `Fakes/FakeGraph.cs` | Stands in for Graph and SharePoint, so no test calls a real tenant. |
| `TempFolder.cs` | A temporary folder per test, so tests never touch the user's real files. |

## Build output

`bin/` and `obj/` (in `src/TenantLens/` and `tests/`), `dist/` and `TestResults/` are created by builds and test runs. They are not in Git.
