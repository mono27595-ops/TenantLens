<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/banner-dark.png">
    <img alt="Tenant Lens - Tenant insights tool" src="docs/images/banner-light.png" width="560">
  </picture>
</h1>

<p>
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-0078D4"></a>
  <a href="https://learn.microsoft.com/dotnet/core/whats-new/dotnet-10/overview"><img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white"></a>
  <a href="https://learn.microsoft.com/windows/apps/winui/winui3/"><img alt="WinUI 3" src="https://img.shields.io/badge/UI-WinUI%203-0078D4"></a>
  <a href="https://learn.microsoft.com/graph/overview"><img alt="Microsoft Graph" src="https://img.shields.io/badge/data-Microsoft%20Graph-0078D4"></a>
  <br>
  <a href="https://claude.com/claude-code"><img alt="Built with Claude Code" src="https://img.shields.io/badge/built%20with-Claude%20Code-D97757?logo=claude&logoColor=white"></a>
  <a href=".github/workflows/sonar.yml"><img alt="Code analysis: SonarQube Cloud" src="https://img.shields.io/badge/code%20analysis-SonarQube%20Cloud-126ED3?logo=sonarqubecloud&logoColor=white"></a>
  <a href="tests"><img alt="Tests: xUnit" src="https://img.shields.io/badge/tests-xUnit-5E2B97"></a>
</p>

A Windows desktop app created to provide Microsoft tenant administrators an easy way to access the tenant information for the cases not handled by the Microsoft GUI. The application uses Microsoft's WinUI 3 for the GUI and the Graph API for the data gathering.

![The Tenant check tab listing the issues found in a tenant](docs/images/screenshots/health-check-issues.png)

<sub>The Tenant check tab with sample data from the fictional Contoso tenant.</sub>

| Tab | What it does |
| --- | --- |
| **Email hunt** | Finds the users and groups that use an email address as a primary address or alias. |
| **Intune assignments** | Lists the Intune items assigned directly to a group, given the group's name or object ID. |
| **SharePoint access** | Lists the SharePoint sites, libraries, folders and files a person can access, given their email address, UPN or object ID. |
| **SharePoint storage** | Lists the 100 largest folders across all SharePoint sites, from a minimum size and up to three levels deep. |
| **Cleanup report** | Lists users and devices with no activity for 90 days, and empty groups, so you can review them before removing them. It never deletes anything. |
| **User requests** | Lists what users asked admins for: app consent requests, emails reported as phishing or junk, and access package requests, with the pending ones first. |
| **Tenant check** | Checks identity, apps, devices, Defender, email DNS records and licences across the tenant, and lists each check as Pass, Issue or n/a. Also gathers the open recommendations from Secure Score, Entra ID and Defender for Endpoint. |
| **User checker** | Checks one person's account, sign-ins, admin roles, inbox rules, consented apps, OneDrive storage and Intune devices, and lists the problems found. |

See [Features](docs/features.md) for how each tab searches and what its results mean.

## Prerequisites

- Windows 10 1809 or later (x64)
- Windows Hello (PIN, face or fingerprint) set up for the Windows account that runs Tenant Lens, in **Settings > Accounts > Sign-in options**
- .NET 10 Runtime (x64):

  Download the installer: [dotnet-runtime-win-x64.exe](https://aka.ms/dotnet/10.0/dotnet-runtime-win-x64.exe)

  Or install it with winget:

  ```
  winget install -e --id Microsoft.DotNet.Runtime.10
  ```

- Windows App Runtime 2.7 (x64):

  Download the installer: [windowsappruntimeinstall-x64.exe](https://aka.ms/windowsappsdk/2.7/latest/windowsappruntimeinstall-x64.exe)

  Or install it with winget:

  ```
  winget install -e --id Microsoft.WindowsAppRuntime.2
  ```

## Configuration

In order to provide the data Tenant Lens needs an app registration in your Microsoft Entra ID tenant, with a certificate whose key is in the PC's TPM or protected by Windows Hello, and read-only **application** permissions.

See the [Secure Entra ID setup](docs/entra-setup.md) for configuration steps and details on the permissions needed for each function.

## Run

1. Open `TenantLens.exe`. The whole app is in this one file, so you can keep it in any folder. At the first start, a welcome message links to the setup guide, and Tenant Lens asks which Microsoft products your tenant uses. It then hides the tabs and checks for products you do not use, and lists exactly the permissions the app registration needs. You can change the products later in Settings.
2. Select **Settings** (the gear icon at the top right), enter the Tenant ID and Client ID of the app registration and choose the certificate from the Windows certificate store. Settings are saved in `%LOCALAPPDATA%\TenantLens\config.json`. The certificate's key stays in the TPM or with Windows Hello, and no password is needed.
3. Run a search. In **secure mode**, the default, each query connects when it starts and disconnects when it finishes, and there is no Connect button. If you chose **Stay connected** (at the first start, or in Settings), select **Connect** at the top right, or just run a query; the button shows **Connected** when the tenant accepts the certificate. Each connection starts with a Windows Hello prompt (PIN, face or fingerprint). If no certificate is chosen yet, the first query asks for one.
4. [Features](docs/features.md) describes each tab, its results and its limits.

With **Stay connected**, select **Connected** and then **Disconnect** to disconnect. Closing the app, or changing the Tenant ID, Client ID or certificate in Settings, also disconnects it. Tenant Lens never gets the certificate's key: it asks Windows to sign with it.

Select **About** (the ⓘ icon at the top right) to see the version, the author and a link to this repository.

**Export to Excel** saves the results to an `.xlsx` file. Exported files can contain sensitive tenant data, such as email addresses, group memberships and who can open which files. Store them where others cannot read them, share them only with people allowed to see that data, and delete them when no longer needed.

If the app closes unexpectedly, the error is saved in `%LOCALAPPDATA%\TenantLens\error.log`. It contains only the type of error and where in the code it happened, not the error message, search results or sign-in data, so it holds no tenant data.

## Development

[Features](docs/features.md) describes in detail what each tab does, [Project structure](docs/project-structure.md) the folders and files, and [Project principles](docs/project-principles.md) the rules every change follows.

## License

Tenant Lens is made by Łukasz "Mono" Gryz and released under the [MIT License](LICENSE). The [privacy policy](PRIVACY.md) says what the app stores and which services it connects to, and the [third-party notices](THIRD-PARTY-NOTICES.md) list the components it uses and their licences.
