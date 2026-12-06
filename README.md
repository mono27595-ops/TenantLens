# Tenant Lens

A Windows desktop app (WinUI 3, .NET 8) for looking things up in a Microsoft 365 / Entra ID tenant. It only reads data.

| Tab | What it does |
| --- | --- |
| **Email search** | Finds the users and groups that use an email address as a primary address or alias. |
| **Intune assignments** | Lists the Intune items assigned to a group, given the group's name. |

## Setup

Tenant Lens needs an app registration in your Microsoft Entra ID tenant, with delegated, read-only Microsoft Graph permissions and no client secret. The Intune tab also needs an Intune role that can view the items.

Follow [Secure Entra ID setup](docs/entra-setup.md) for the steps, the permissions each tab uses and how to limit who can sign in.

## Build the app

The repository contains only the source code, so build `TenantLens.exe` once before you use it. You need Windows 10 1809 or later (x64) and the .NET 8 SDK (8.0.428 or a later 8.0.4xx patch).

In the project folder, run:

```
powershell -ExecutionPolicy Bypass -File build-small.ps1
```

This creates the app in `dist\TenantLens` (about 11 MB).

## Run

1. Install the Windows App Runtime 1.8 (x64) if the PC does not have it:

   ```
   winget install -e --id Microsoft.WindowsAppRuntime.1.8
   ```

2. Open `dist\TenantLens\TenantLens.exe`.
3. Enter the Tenant ID and Client ID of the app registration. They are saved in `%LOCALAPPDATA%\TenantLens\config.json` when you search.
4. Run a search. The first one opens a Windows account window, where you choose the account to use. It can be different from the one you use for Windows.

The app keeps the sign-in only until it is closed, so restart it to switch accounts.

### Use it on another PC

Copy the whole `dist\TenantLens` folder, not just the `.exe`. The other PC needs Windows 10 1809 or later (x64), the .NET 8 Runtime (x64) and the Windows App Runtime 1.8 (x64), but not the SDK. The app is not code-signed, so Windows may show a warning.

## Intune assignments

Enter the full group name (case does not matter). If there is no exact match, the app suggests groups whose names start with the text. If several groups share the name, all are searched and the Group ID column tells them apart.

The results cover apps, app configuration and protection, configuration profiles, settings catalog, compliance, endpoint security, scripts, remediations, Windows updates, Autopilot, enrollment and more. The full list is `Areas` in `Services/IntuneAssignmentService.cs`. Each result shows whether the group is included or excluded, whether an assignment filter applies and, for apps, the install intent.

Limitations:

- Only direct assignments are listed, not those inherited from a parent group or made to "All users" or "All devices".
- The tab uses the Microsoft Graph **beta** API, which can change, because several Intune item types are not available in v1.0.
- If an area cannot be read, a warning names it and the remaining results are still shown.

## Development

To build and start the app directly from the source code, without creating the `dist` folder:

```
dotnet run --project TenantLens.csproj
```

This also needs the Windows App Runtime 1.8. The build is about 40 MB because it contains the full Windows libraries.

- Close the app and run `build-small.ps1` again after every code or package change, then test a search on each tab. The script removes the parts of the Windows libraries that the current code does not use, so do not copy its files into another build.
- Do not share the output of a plain `dotnet publish`. It leaves out files the interface needs, and the app closes at startup.

### Project layout

- `MainWindow.xaml`, `MainWindow.xaml.cs`: user interface
- `Services/`: sign-in, saved settings and Microsoft Graph queries
- `Models/`: result rows
- `docs/`: Entra ID setup guide
- `build-small.ps1`: builds the small copy in `dist/`
- `TenantLens.WPF/`: earlier WPF version, without the Intune tab. It is not maintained and currently does not build
