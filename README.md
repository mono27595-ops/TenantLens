<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/banner-dark.png">
    <img alt="Tenant Lens - Tenant insights tool" src="docs/images/banner-light.png" width="560">
  </picture>
</h1>

<p>
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-0078D4"></a>
  <a href="TenantLens.csproj"><img alt="Version 1.0.0" src="https://img.shields.io/badge/version-v1.0.0-E05D44"></a>
  <a href="docs/entra-setup.md"><img alt="Docs: setup guide" src="https://img.shields.io/badge/docs-setup%20guide-4C1"></a>
  <a href="docs/project-principles.md"><img alt="Docs: principles" src="https://img.shields.io/badge/docs-principles-4C1"></a>
  <a href="docs/project-structure.md"><img alt="Docs: structure" src="https://img.shields.io/badge/docs-structure-4C1"></a>
  <br>
  <a href="#prerequisites"><img alt="Platform: Windows 10 1809+ x64" src="https://img.shields.io/badge/platform-Windows%2010%201809%2B%20x64-0078D4"></a>
  <a href="https://learn.microsoft.com/dotnet/core/whats-new/dotnet-8/overview"><img alt=".NET 8" src="https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet&logoColor=white"></a>
  <a href="https://learn.microsoft.com/windows/apps/winui/winui3/"><img alt="WinUI 3" src="https://img.shields.io/badge/UI-WinUI%203-0078D4"></a>
  <a href="https://learn.microsoft.com/graph/overview"><img alt="Microsoft Graph" src="https://img.shields.io/badge/data-Microsoft%20Graph-0078D4"></a>
  <br>
  <a href="https://claude.com/claude-code"><img alt="Built with Claude Code" src="https://img.shields.io/badge/built%20with-Claude%20Code-D97757?logo=claude&logoColor=white"></a>
  <a href="https://www.anthropic.com/claude"><img alt="AI model: Claude Opus 5.5" src="https://img.shields.io/badge/AI%20model-Claude%20Opus%205.5-D97757?logo=anthropic&logoColor=white"></a>
  <a href=".github/workflows/sonar.yml"><img alt="Code analysis: SonarQube Cloud" src="https://img.shields.io/badge/code%20analysis-SonarQube%20Cloud-126ED3?logo=sonarqubecloud&logoColor=white"></a>
  <a href=".github/workflows/sonar.yml"><img alt="CI: GitHub Actions" src="https://img.shields.io/badge/CI-GitHub%20Actions-2088FF?logo=githubactions&logoColor=white"></a>
  <a href="tests/TenantLens.Tests"><img alt="Tests: xUnit" src="https://img.shields.io/badge/tests-xUnit-5E2B97"></a>
</p>

A Windows desktop app created to provide microsoft tenant administrators an easy way to access the tenant information for the cases not handled by the microsoft gui. Application uses microsofts WinUI 3 for gui and Graph api for the data gathering.

| Tab | What it does |
| --- | --- |
| **Email search** | Finds the users and groups that use an email address as a primary address or alias. |
| **Intune assignments** | Lists the Intune items assigned to a group, given the group's name or object ID. |
| **SharePoint access** | Lists the SharePoint sites, libraries, folders and files a person can access, given their email address, UPN or object ID. |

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

Tenant Lens needs an app registration in your Microsoft Entra ID tenant, with a certificate and read-only **application** permissions, and no client secret. No user signs in: the app connects as itself, so whoever has the certificate file and its password can read the whole tenant. Protect them like an admin password.

Follow [Secure Entra ID setup](docs/entra-setup.md) for the steps, the permissions each tab uses and how to limit the risk.

## Run

1. Open `TenantLens.exe`. The whole app is in this one file, so you can keep it in any folder. At the first start, a welcome message links to the setup guide.
2. Select **Settings** (the gear icon at the top right), enter the Tenant ID and Client ID of the app registration and choose the certificate's `.pfx` file. Settings are saved in `%LOCALAPPDATA%\TenantLens\config.json`. The certificate password is never saved.
3. Select **Connect** at the top right and enter the certificate's password. If no certificate file is chosen yet, Connect asks for it first. The button shows **Connected** when the tenant accepts the certificate.
4. Run a search.

To disconnect, select **Connected** and then **Disconnect**. Closing the app, or changing the Tenant ID, Client ID or certificate in Settings, also disconnects it. The certificate's key is kept in memory only while connected.

Intune assignments and SharePoint access also accept the object ID (GUID) of the group or person instead of its name or address. Email search takes only an email address. Spaces and invisible characters copied along with a value are removed.

Click a column name to sort the results by it, and click it again to reverse the order. Drag the line between two column names to change a column's width. **Export to Excel** saves the results, in the order shown, as an `.xlsx` file. Every cell is saved as text, so nothing in the results can run as a formula.

The status of the last search is shown under the results.

Select **About** (the ⓘ icon at the top right) to see the version, the author and a link to this repository.

If the app closes unexpectedly, the error is saved in `%LOCALAPPDATA%\TenantLens\error.log`. It contains only the error and where in the code it happened, not search results or sign-in data.

## Intune assignments

Enter the full group name (case does not matter) or the group's object ID. If several groups share the name, all are searched and the results include all of them. To search only one, enter its object ID.

Names copied from documents often differ invisibly from the name in Entra ID, for example by a space at the start or end, or an en dash (–) instead of a hyphen (-). If there is no exact match, the app also finds a group whose name differs only in spaces, dash characters or letter case, and says so. Otherwise it suggests groups with similar names.

The results cover apps, app configuration and protection, configuration profiles, settings catalog, compliance, endpoint security, scripts, remediations, Windows updates, Autopilot, enrollment and more. The full list is `Areas` in `Services/IntuneAssignmentService.cs`. Each result shows whether the group is included or excluded, whether an assignment filter applies and, for apps, the install intent.

Limitations:

- Only direct assignments are listed, not those inherited from a parent group or made to "All users" or "All devices".
- The tab uses the Microsoft Graph **beta** API, which can change, because several Intune item types are not available in v1.0.
- If an area cannot be read, a warning names it and the remaining results are still shown.

## SharePoint access

Enter the person's UPN, email address or object ID. Microsoft 365 cannot list everything a person can access, so the tab checks the permissions of every library, folder and file on every site. In a large tenant this can take a long time. Results appear while the search runs, and **Stop** ends it early and keeps them. Double-click a result to open it in the browser.

The **Through** column shows how the person gets access:

| Through | Meaning |
| --- | --- |
| Direct | The person was given access by name. |
| Entra group, Owner of Entra group | Through membership of the named group, or as owner of a Microsoft 365 group. For nested membership, "member through" lists the groups in between, starting with the one the person is a direct member of. |
| SharePoint group | Through a site's Owners, Members, Visitors or other SharePoint group, and how the person is in it. |
| Everyone except external users, Everyone | Given to all members of the organization. External users only get "Everyone". |
| Sharing link for specific people | A sharing link that names the person. |
| Sharing link for the whole organization / for anyone | Anyone who has the link can open the item. The person may not have it. |
| Inherited from, Also inherited from | The item gets this access from the named library or folder above it. "Also" means it has access of its own as well. |

Things to know:

- **Include inherited items** (on by default) also lists every folder and file the person can open because it inherits access from a library or folder above it. The **Through** column then starts with "Inherited from" and the place the access comes from. Turn it off in a large tenant to list only the libraries and the items with their own permissions. A library or folder in those results includes everything inside it, unless an item has its own permissions.
- Sites where the person is a site admin are listed as **Site**. Site admins can open everything on the site.
- OneDrive is skipped unless **Include OneDrive** is checked, because it usually holds most of the files.
- Only document libraries are checked, not SharePoint lists.
- Access through admin roles, such as SharePoint Administrator, is not listed.
- If a site, library or SharePoint group cannot be read, a warning names it and the remaining results are still shown.

## Development

[Project structure](docs/project-structure.md) describes the folders and files, and [Project principles](docs/project-principles.md) lists the rules every change follows.

## License

Tenant Lens is made by Łukasz "Mono" Gryz and released under the [MIT License](LICENSE).
