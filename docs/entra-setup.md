# Secure Entra ID setup

How to prepare a Microsoft Entra ID tenant for Tenant Lens, with the risk kept as small as possible.

No user signs in to Tenant Lens. It signs in as the app itself, with a certificate and **application** permissions, and reads the tenant through Microsoft Graph and SharePoint. It needs no client secret and no redirect URI. Never create a client secret.

> [!WARNING]
> Whoever can use the certificate's private key can read everything the app registration's permissions allow, across the whole tenant, without signing in as a user. MFA, Conditional Access for users and app assignment do not apply to it.
>
> Tenant Lens uses only a certificate whose key is protected ([step 2](#2-create-the-certificate)): kept in the PC's TPM chip, which it never leaves, or kept by Windows Hello, which asks for your PIN, face or fingerprint before each use. A TPM key can be used by programs running as your Windows account on this PC: protect that account with Windows Hello, and lock the PC when you leave it.
>
> What that is depends on the tabs you set up in [step 4](#4-add-the-permissions):
>
> - **Email hunt:** every user's profile, and every group with its members and conversations.
> - **Intune assignments:** every group, and every Intune app, policy, profile and script, including the contents of scripts.
> - **SharePoint access:** every user, group and other directory object, and every file on every SharePoint site and OneDrive. Tenant Lens reads only permissions, not file contents, but these permissions allow both.
> - **Cleanup report:** every user, group and Entra device, every device managed by Intune with its hardware details, and, for inactive users, **all sign-in and audit logs** of the tenant. Tenant Lens reads only each user's last sign-in date, but `AuditLog.Read.All` allows reading every log.
>
> - **User requests:** every app consent request with the user's reason, the emails users reported (subject, sender and recipient, not the content), and every access package request.
>
> - **Health check:** with all its permissions, the settings of most of the tenant, and Defender incidents and vulnerabilities. It never reads BitLocker keys or LAPS passwords.
>
> Adding only the permissions for the tabs you use limits what a misused certificate can read.

Menu names in the admin centers can change slightly over time.

## Before you start

You need an account that can create app registrations and grant admin consent for Microsoft Graph and SharePoint. Use it only for this setup, not for running the app.

- **Cloud Application Administrator** (or Application Administrator) can create the app registration and upload the certificate.
- Admin consent for **Microsoft Graph application permissions** needs **Privileged Role Administrator** or Global Administrator. If you use Privileged Identity Management, activate the role only for this step. Alternatively, request permission approval from the designated person.

## 1. Register the app

1. In the [Entra admin center](https://entra.microsoft.com), go to **Entra ID > App registrations > New registration** and enter a name, for example `Tenant Lens`.
2. Under **Supported account types**, choose **Accounts in this organizational directory only** (single tenant).
3. Leave **Redirect URI** and **Service management reference** empty, then select **Register**.
4. On the app's **Overview** page, copy the **Application (client) ID** and the **Directory (tenant) ID**. You enter them in Tenant Lens.

No other settings are needed. Without a redirect URI, nobody can sign in to the app as a user, and **Allow public client flows** under **Authentication** stays at its default, **No**.

## 2. Create the certificate

Tenant Lens accepts only a certificate in your Windows certificate store whose private key is protected, in one of two ways:

- **Key in the TPM (recommended):** the key is created inside the PC's TPM 2.0 chip and can never leave it, so there is no file to steal and no password to type. The steps below create one.
- **Key protected by Windows Hello:** the key is kept by the Windows Hello key provider, which asks for your PIN, face or fingerprint each time the key is used, also on a PC without a TPM. Such certificates are usually issued by your organization, for example through Windows Hello for Business. Tenant Lens lists them as **Windows Hello**; this guide does not cover creating them.

Certificates with other keys, such as `.pfx` files or keys kept in software without Windows Hello, are not accepted.

### Create a certificate with its key in the TPM

1. Check the TPM: press **Win + R**, enter `tpm.msc`. **Status** must say **The TPM is ready for use**, and **TPM Manufacturer Information** must show **Specification Version: 2.0**.
2. Check Windows Hello: in **Settings > Accounts > Sign-in options**, **PIN (Windows Hello)** (or face or fingerprint) must be set up for your account. If not, set it up there. Anyone signed in as your Windows account can use the TPM key, so Windows Hello must protect that account.
3. On the PC that runs Tenant Lens, open PowerShell as yourself (not as administrator) and run:

```powershell
$folder = "$env:USERPROFILE\TenantLens"
New-Item -ItemType Directory -Force $folder | Out-Null
$cert = New-SelfSignedCertificate -Subject "CN=Tenant Lens" -CertStoreLocation Cert:\CurrentUser\My `
    -Provider "Microsoft Platform Crypto Provider" -KeyExportPolicy NonExportable `
    -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -KeyUsage DigitalSignature `
    -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.2") -NotAfter (Get-Date).AddMonths(12)
Export-Certificate -Cert $cert -FilePath "$folder\TenantLens.cer" | Out-Null
$cert.Thumbprint
```

What the command does, and why:

| Part | Why |
| --- | --- |
| `-CertStoreLocation Cert:\CurrentUser\My` | The certificate belongs to your Windows account only, not to every account on the PC |
| `-Provider "Microsoft Platform Crypto Provider"` | The key is created inside the TPM. If the PC has no usable TPM, the command fails instead of creating a weaker key |
| `-KeyExportPolicy NonExportable` | Windows refuses to export the key, so it cannot be copied to a file |
| `-KeyUsage DigitalSignature` and the `-TextExtension` (Client Authentication) | The certificate can only sign in to services, not encrypt data or act as a website or code-signing certificate |
| `-NotAfter (Get-Date).AddMonths(12)` | The certificate expires after 12 months, so a forgotten one stops working |
| `Export-Certificate` | Saves only the public part, `TenantLens.cer`, for the upload in step 3. It is not secret |

- The certificate stays in your Windows certificate store (**Current User > Personal**), with its key in the TPM. Tenant Lens lists it as **key in TPM**.
- The last line shows the certificate's thumbprint. Entra and Tenant Lens show it too, so you can tell certificates apart.

The certificate works only on this PC: to use Tenant Lens on another PC, create a certificate there and upload it too. When the PC is replaced or reset, the key is gone; delete its certificate from the app registration. Create a new certificate before this one expires.

## 3. Upload the certificate

In the app registration, go to **Certificates & secrets > Certificates > Upload certificate** and upload `%USERPROFILE%\TenantLens\TenantLens.cer`. Do not create a client secret.

## 4. Add the permissions

Tenant Lens lists the permissions for the products your tenant uses when it first starts, and again when you change the products in Settings. That list is the shortest one for your tenant; the tables below list every permission and why it is needed.

1. Go to **API permissions > Add a permission** and add these as **Application permissions** for the tabs you will use:

   | API | Permission | Email hunt | Intune assignments | SharePoint access | Cleanup report |
   | --- | --- | :---: | :---: | :---: | :---: |
   | Microsoft Graph | `User.Read.All` | ✔ | | ✔ | Inactive users |
   | Microsoft Graph | `Group.Read.All` | ✔ | ✔ | ✔ | Empty groups |
   | Microsoft Graph | `Directory.Read.All` | | | ✔ | |
   | Microsoft Graph | `AuditLog.Read.All` | | | | Inactive users |
   | Microsoft Graph | `Device.Read.All` | | | | Inactive Entra devices |
   | Microsoft Graph | `DeviceManagementManagedDevices.Read.All` | | | | Inactive Intune devices |
   | Microsoft Graph | `DeviceManagementApps.Read.All` | | ✔ | | |
   | Microsoft Graph | `DeviceManagementConfiguration.Read.All` | | ✔ | | |
   | Microsoft Graph | `DeviceManagementScripts.Read.All` | | ✔ | | |
   | Microsoft Graph | `DeviceManagementServiceConfig.Read.All` | | ✔ | | |
   | Microsoft Graph | `Sites.Read.All` | | | ✔ | |
   | SharePoint | `Sites.Read.All` | | | ✔ | |

   On the Cleanup report tab, each option needs only the permissions in its own column, so add only those for the options you use.

2. Remove any **Delegated** permissions. Tenant Lens no longer uses them.
3. Select **Grant admin consent**. Each row should show a green "Granted" status.

Add only the permissions for the tabs you need, and never one that contains `Write`. All of them are read-only: Tenant Lens never changes anything in the tenant.

### Why each permission is needed

| Permission | What Tenant Lens reads with it |
| --- | --- |
| Graph `User.Read.All` | **Email hunt:** finds users whose email address, alias (`proxyAddresses`, `otherMails`) or UPN is the searched address. **SharePoint access:** finds the person by UPN, email address or object ID. **Cleanup report:** lists every user, with when the account was created and whether it is enabled. |
| Graph `Group.Read.All` | **Email hunt:** finds groups whose email address or alias is the searched address. **Intune assignments:** finds the group by name or object ID, and suggests similar names when none matches. **SharePoint access:** reads which groups each of the person's groups belongs to, to show nested membership. **Cleanup report:** lists every group and whether it has members. |
| Graph `Directory.Read.All` | **SharePoint access:** lists the groups the person is a member of, directly and through nested groups. With application permissions, Microsoft Graph allows this only with `Directory.Read.All`. |
| Graph `AuditLog.Read.All` | **Cleanup report:** reads each user's last sign-in date (`signInActivity`). Microsoft Graph returns it only with this permission, together with `User.Read.All`. It also needs a Microsoft Entra ID P1 or P2 licence in the tenant. |
| Graph `Device.Read.All` | **Cleanup report:** lists every device in Entra ID with its last sign-in date (`approximateLastSignInDateTime`). |
| Graph `DeviceManagementManagedDevices.Read.All` | **Cleanup report:** lists every device managed by Intune with the date it last checked in (`lastSyncDateTime`). |
| Graph `DeviceManagementApps.Read.All` | **Intune assignments:** apps, app configuration and app protection policies, iOS provisioning profiles, eBooks and policy sets, with their assignments. |
| Graph `DeviceManagementConfiguration.Read.All` | **Intune assignments:** configuration profiles, settings catalog, administrative templates, endpoint security, BIOS configuration, compliance policies and Windows update profiles, with their assignments. |
| Graph `DeviceManagementScripts.Read.All` | **Intune assignments:** PowerShell scripts, remediations, macOS shell scripts and custom attributes, with their assignments. |
| Graph `DeviceManagementServiceConfig.Read.All` | **Intune assignments:** Autopilot profiles, enrollment configurations, Apple enrollment profiles, terms and conditions and Company Portal branding, with their assignments. |
| Graph `Sites.Read.All` | **SharePoint access:** lists every site, its document libraries, folders and files, and the permissions on each. |
| SharePoint `Sites.Read.All` | **SharePoint access:** reads each site's admins and the members of its SharePoint groups. Microsoft Graph does not provide them, so Tenant Lens reads them through the SharePoint API. |

> [!NOTE]
> Application permissions are not limited by Intune roles or scope tags, so the Intune tab sees every item in the tenant.

### Health check permissions

The Health check tab reads many areas of the tenant, so it needs more permissions than the other tabs. Each check needs only its own permissions: a check whose permission is missing shows **n/a** and names the permission. Add only the permissions for the checks you want. All are read-only.

**Microsoft Graph application permissions.** Add them like those in step 4:

| Permission | Health checks |
| --- | --- |
| `Application.Read.All` | App secrets and certificates, SAML signing certificates, high-privilege apps, apps without owners, unverified publishers |
| `DelegatedPermissionGrant.Read.All` | High-privilege apps (delegated consent) |
| `Policy.Read.All` | MFA required, legacy authentication, phishing-resistant MFA for admins, device code sign-in, risk policies, report-only policies, guest invitations and guest access, app registration and tenant creation by users, cross-tenant access defaults, user consent, admin consent workflow |
| `RoleManagement.Read.Directory` | Global Administrators, permanent privileged roles, disabled and synced admins, admin roles given to groups (with `Group.Read.All`) |
| `AuditLog.Read.All` | MFA registration checks, stale users, app credentials added recently. It also allows reading all sign-in and audit logs |
| `User.Read.All`, `Group.Read.All`, `Device.Read.All` | Sync errors, disabled accounts, stale users and devices, group owners, dynamic groups, group licensing errors |
| `Organization.Read.All`, `OnPremDirectorySynchronization.Read.All`, `Domain.Read.All` | Directory sync, password hash sync, domains, email DNS records, contacts |
| `IdentityRiskyUser.Read.All`, `IdentityRiskyServicePrincipal.Read.All` | Risky users and service principals |
| `DeviceManagementServiceConfig.Read.All`, `DeviceManagementApps.Read.All`, `DeviceManagementConfiguration.Read.All` | Apple tokens, Intune connectors and partners, compliance settings, unassigned policies |
| `DeviceManagementManagedDevices.Read.All` | Compliance, check-in, BitLocker, Windows 10, duplicates, Autopilot, Defender onboarding |
| `BitlockerKey.ReadBasic.All` | Recovery keys stored in Entra ID. It reads only key IDs, never the keys |
| `DeviceLocalCredential.ReadBasic.All` | Windows LAPS coverage. It reads only device IDs, never the passwords |
| `SecurityIncident.Read.All`, `SecurityEvents.Read.All`, `SecurityIdentitiesSensors.Read.All` | Open incidents, Secure Score and its improvement actions, Defender for Identity sensors |
| `DirectoryRecommendations.Read.All` | Entra ID recommendations (the list in the Entra admin center under **Overview > Recommendations**) |
| `SharePointTenantSettings.Read.All` | Tenant sharing level |
| `LicenseAssignment.Read.All`, `ServiceHealth.Read.All`, `ServiceMessage.Read.All` | Licences and subscriptions, service health, Message center |

**Defender for Endpoint API.** In **API permissions > Add a permission > APIs my organization uses**, search for **WindowsDefenderATP** and add the application permissions **`Machine.Read.All`** (onboarding and sensors), **`Vulnerability.Read.All`** (exploited vulnerabilities) and **`SecurityRecommendation.Read.All`** (security recommendations), then grant admin consent.

### User checker permissions

The User checker uses permissions from the Health check list above: `User.Read.All`, `Group.Read.All` and `RoleManagement.Read.Directory` (admin roles, also through groups), `AuditLog.Read.All` (sign-in logs, Entra ID P1, and password and MFA changes), `DelegatedPermissionGrant.Read.All` and `Application.Read.All` (apps the user consented to), `Domain.Read.All` (which inbox rules forward outside the organization), `IdentityRiskyUser.Read.All`, `DeviceManagementManagedDevices.Read.All`, `DeviceManagementConfiguration.Read.All` and `DeviceManagementApps.Read.All`. For the Defender alerts of each device, add **`Alert.Read.All`** to the **WindowsDefenderATP** permissions, next to `Machine.Read.All`.

The User checker also needs these Microsoft Graph application permissions:

| Permission | User checker checks |
| --- | --- |
| `ExchangeMessageTrace.Read.All` | Failed or blocked mail. Reads the message trace: senders, recipients, subjects and delivery status, not message content |
| `SecurityAlert.Read.All` | Open security incidents involving the user. Together with `SecurityIncident.Read.All`, it lets Tenant Lens read the alerts in each incident to find the user |
| `eDiscovery.Read.All` | eDiscovery holds. It can also read the cases, searches and results in Purview eDiscovery |
| `MailboxSettings.Read` | Suspicious inbox rules. It reads every user's inbox rules and mailbox settings, such as automatic replies, but not their mail |

**Message trace needs one setup step in the tenant.** Microsoft's message trace API answers only when the tenant has a service principal for its "Transport Data Platform" app. An admin with Application Administrator or a higher role creates it once, in PowerShell:

```powershell
Install-Module Microsoft.Graph.Applications -Scope CurrentUser
Connect-MgGraph -Scopes "Application.ReadWrite.All"
New-MgServicePrincipal -AppId 8bd644d1-64a1-4d4b-ae52-2e0cbf64e373
```

Without it, the mail check shows n/a with a 401 error.

### User requests permissions

Each option of the User requests tab needs one Microsoft Graph application permission. Add only those for the options you use:

| Permission | Option | Reads |
| --- | --- | --- |
| `ConsentRequest.Read.All` | App consent | Requests from users to approve an app, with the permissions asked for and the user's reason. The requests exist only when the [admin consent workflow](https://learn.microsoft.com/entra/identity/enterprise-apps/configure-admin-consent-workflow) is turned on |
| `ThreatSubmission.Read.All` | Reported emails | Emails users reported with the Report button: subject, sender, recipient, the category they chose and Microsoft's verdict, not the message content. Needs Exchange Online; the verdict needs Defender for Office 365 |
| `EntitlementManagement.Read.All` | Access packages | Access package requests, with the requestor and their justification. It can also read every catalog, access package and assignment. Needs Entra ID P2 or Entra ID Governance |

PIM role activation requests are not listed: Microsoft allows an app to read them only with a ReadWrite permission, which Tenant Lens never asks for.

## 5. Connect

1. In Tenant Lens, select **Settings** (the gear icon at the top right, or **Open Settings** in the welcome message shown at the first start) and enter the Tenant ID and Client ID from step 1.
2. Under **Certificate in the Windows store**, choose **Tenant Lens - expires ... - key in TPM - <thumbprint>** (or your Windows Hello certificate), and select **Save**.
3. Run a query on any tab. In **secure mode**, the default, Tenant Lens connects when the query starts and disconnects when it finishes; there is no Connect button. If you chose **Stay connected** instead, select **Connect** at the top right; it shows **Connected** when the tenant accepts the certificate.

If no certificate is chosen yet, the first query asks for one. Tenant Lens saves only the certificate's thumbprint. It never gets the key: it asks Windows to sign with it. With a Windows Hello certificate, Windows asks for your PIN, face or fingerprint at each connection: in secure mode before every query, and during a long query about once an hour.

## 6. Limit the risk

- Use the certificate only on the admin's own PC, and only for this app.
- Keep **secure mode** on (**Settings > Connection**, on by default): no sign-in or token is kept between queries.
- If you have Microsoft Entra Workload ID, create a Conditional Access policy for workload identities that allows this app only from your organization's network.
- Review the app's sign-ins under **Sign-in logs > Service principal sign-ins**.
- When Tenant Lens is not needed for a while, delete the certificate from the app registration and add it again when needed.
- To remove a tab's access, delete its permissions from the app registration (step 4).

## Upgrading from an earlier version

Earlier versions signed users in with delegated permissions and used the certificate only for the SharePoint access tab. To move an existing app registration:

1. Add the application permissions of step 4 and grant admin consent.
2. Remove the delegated permissions and every redirect URI (`ms-appx-web://...` and `http://localhost`).
3. Get a certificate whose key is in the TPM or protected by Windows Hello (step 2), and upload it (step 3). Certificates from `.pfx` files no longer work: see below.
4. The user group assigned to the app, the Intune role assignment and the Conditional Access policy made for Tenant Lens users are no longer used by Tenant Lens. Remove them if nothing else needs them.
5. Earlier versions of this guide removed the certificate from the Windows certificate store but left a copy of its private key on the PC. Create a new certificate with steps 2 and 3, then delete the old one from the app registration under **Certificates & secrets**.
6. Earlier versions of this guide also listed `Directory.Read.All` for Email hunt. Only the SharePoint access tab needs it. If you don't use that tab, remove `Directory.Read.All`.

Tenant Lens removes the certificate password saved by earlier versions from its settings file the first time it starts.

### Moving from a `.pfx` file

Tenant Lens no longer opens `.pfx` files. To move:

1. Get a certificate whose key is in the TPM or protected by Windows Hello (step 2), and upload it (step 3).
2. In Tenant Lens, choose it in **Settings** (step 5).
3. Delete the old certificate from the app registration under **Certificates & secrets**, then delete the `.pfx` file. Tenant Lens removes the file's path from its settings file the first time it starts.

## Check the setup

| Check | Expected result |
| --- | --- |
| Run a query on any tab (or, with **Stay connected**, select **Connect**) | Results appear, or the button shows **Connected** |
| Search on each tab you set up | Results appear without a "could not be read" warning |

If something does not work:

| Problem | What to check |
| --- | --- |
| "The certificate could not be used: ... no longer in your Windows certificate store" | The certificate was deleted, or it was created by another Windows account or on another PC. Get one with step 2, and choose it in Settings |
| "The certificate's key is neither in the TPM nor protected by Windows Hello" | The certificate's key is kept in software without Windows Hello. Choose a certificate whose key is in the TPM or protected by Windows Hello (step 2) in Settings |
| A certificate is missing from **Certificate in the Windows store** | Tenant Lens lists only certificates of your own Windows account (**Current User > Personal**) whose key is in the TPM or kept by Windows Hello, and that have not expired |
| "The operation was canceled by the user" | The Windows Hello prompt for a Windows Hello certificate was cancelled. Run the query again |
| `AADSTS700027` | The certificate uploaded to the app registration is not the one chosen in Tenant Lens |
| `AADSTS700016` or `AADSTS90002` | The Client ID or Tenant ID in Settings is wrong |
| `403` or "Insufficient privileges" | An application permission from step 4 is missing, or admin consent was not granted |
| Cleanup report: "Users: 403 ... premium license" | Sign-in dates need a Microsoft Entra ID P1 or P2 licence in the tenant. The other Cleanup report options still work |
| "Site admins could not be read" or "members of SharePoint group could not be read", with `401 ... invalid_client` | Admin consent for the **SharePoint** application permission is missing, or it was added as Delegated instead of Application |
| The same message without `401` | The members of that SharePoint group are hidden from others |
| Still failing after you fixed a permission | Tenant Lens keeps a token for about an hour. Disconnect, then connect again |

## Keep it secure

- Replace the certificate before it expires, and delete the old one from the app registration.
- To delete a TPM certificate from the PC, together with its key, run `Remove-Item Cert:\CurrentUser\My\<thumbprint> -DeleteKey`.
- When the app is no longer used, delete the app registration and the certificate on the PC.
