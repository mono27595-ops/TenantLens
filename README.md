# Tenant Lens

A Windows desktop app created to provide microsoft tenant administrators an easy way to access the tenant information for the cases not handled by the microsoft. Application uses microsofts WinUI 3 for gui and Graph api for the data gathering.

| Tab | What it does |
| --- | --- |
| **Email search** | Finds the users and groups that use an email address as a primary address or alias. |
| **Intune assignments** | Lists the Intune items assigned to a group, given the group's name. |

## Prerequisites

- Windows 10 1809 or later (x64)
- .NET 8 Runtime (x64):

  ```
  winget install -e --id Microsoft.DotNet.Runtime.8
  ```

- Windows App Runtime 1.8 (x64):

  ```
  winget install -e --id Microsoft.WindowsAppRuntime.1.8
  ```

## Configuration

Tenant Lens needs an app registration in your Microsoft Entra ID tenant, with delegated, read-only Microsoft Graph permissions and no client secret. The Intune tab also needs an Intune role that can view the items.

Follow [Secure Entra ID setup](docs/entra-setup.md) for the steps, the permissions each tab uses and how to limit who can sign in.

## Run

1. Open `TenantLens.exe`. Keep it in the same folder as the files that come with it.
2. Enter the Tenant ID and Client ID of the app registration. They are not saved, so enter them each time you start the app.
3. Run a search. The first one opens a Windows account window, where you choose the account to use. It can be different from the one you use for Windows.

The app keeps the sign-in only until it is closed, so restart it to switch accounts.

## Intune assignments

Enter the full group name (case does not matter). If there is no exact match, the app suggests groups whose names start with the text. If several groups share the name, all are searched and the Group ID column tells them apart.

The results cover apps, app configuration and protection, configuration profiles, settings catalog, compliance, endpoint security, scripts, remediations, Windows updates, Autopilot, enrollment and more. The full list is `Areas` in `Services/IntuneAssignmentService.cs`. Each result shows whether the group is included or excluded, whether an assignment filter applies and, for apps, the install intent.

Limitations:

- Only direct assignments are listed, not those inherited from a parent group or made to "All users" or "All devices".
- The tab uses the Microsoft Graph **beta** API, which can change, because several Intune item types are not available in v1.0.
- If an area cannot be read, a warning names it and the remaining results are still shown.
