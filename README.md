# Tenant Email Finder

A Windows desktop app (WinUI 3, .NET 8) for looking things up in a Microsoft 365 / Entra ID tenant. It only reads data.

| Tab | What it does |
| --- | --- |
| **Email search** | Finds the users and groups that use an email address as a primary address or alias. |
| **Intune assignments** | Lists the Intune items assigned to a group, given the group's name. |

## Setup

Create an app registration in the Microsoft Entra admin center:

1. Under **Authentication**, add the platform **Mobile and desktop applications** with the redirect URI `http://localhost`.
2. Under **API permissions**, add these **delegated** Microsoft Graph permissions and grant admin consent:

| Permission | Email search | Intune assignments |
| --- | :---: | :---: |
| `User.Read.All` | ✔ | |
| `Directory.Read.All` | ✔ | |
| `Group.Read.All` | ✔ | ✔ |
| `DeviceManagementApps.Read.All` | | ✔ |
| `DeviceManagementConfiguration.Read.All` | | ✔ |
| `DeviceManagementScripts.Read.All` | | ✔ |
| `DeviceManagementServiceConfig.Read.All` | | ✔ |

For the Intune tab, the signed-in account also needs an Intune role that can view these items.

## Run

Requires Windows 10 1809 or later (x64), the .NET 8 SDK (8.0.428 or a later 8.0.4xx patch) and the Windows App Runtime 1.8.

```
dotnet run --project TenantEmailFinder.csproj
```

Enter the Tenant ID and Client ID of the app registration. They are saved in `%LOCALAPPDATA%\TenantEmailFinder\config.json` after the first search. Sign-in opens in the browser.

## Intune assignments

Enter the full group name (case does not matter). If there is no exact match, the app suggests groups whose names start with the text. If several groups share the name, all are searched and the Group ID column tells them apart.

The results cover apps, app configuration and protection, configuration profiles, settings catalog, compliance, endpoint security, scripts, remediations, Windows updates, Autopilot, enrollment and more. The full list is `Areas` in `Services/IntuneAssignmentService.cs`. Each result shows whether the group is included or excluded, whether an assignment filter applies and, for apps, the install intent.

Limitations:

- Only direct assignments are listed, not those inherited from a parent group or made to "All users" or "All devices".
- The tab uses the Microsoft Graph **beta** API, which can change, because several Intune item types are not available in v1.0.
- If an area cannot be read, a warning names it and the remaining results are still shown.

## Project layout

- `MainWindow.xaml`, `MainWindow.xaml.cs`: user interface
- `Services/`: sign-in, saved settings and Microsoft Graph queries
- `Models/`: result rows
- `TenantEmailFinder.WPF/`: earlier WPF version, without the Intune tab
