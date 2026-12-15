# Secure Entra ID setup

How to prepare a Microsoft Entra ID tenant for Tenant Lens, with the risk kept as small as possible.

No user signs in to Tenant Lens. It signs in as the app itself, with a certificate and **application** permissions, and reads the tenant through Microsoft Graph and SharePoint. It needs no client secret and no redirect URI. Never create a client secret.

> [!WARNING]
> The certificate lets Tenant Lens read everything its permissions allow, across the whole tenant, without a user sign-in, MFA or Conditional Access. Its key cannot be copied off the PC, but programs running as your Windows account can use it, so protect the account with Windows Hello and lock the PC when you leave it. Add only the permissions for the tabs you use.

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

Tenant Lens uses a certificate from your Windows certificate store whose key is protected:

- **Key in the TPM (recommended):** the key is created inside the PC's TPM 2.0 chip and never leaves it. The steps below create one.
- **Key protected by Windows Hello:** Windows asks for your PIN, face or fingerprint each time the key is used, also on a PC without a TPM. Such certificates usually come from your organization, for example through Windows Hello for Business.

Other certificates, such as `.pfx` files, are not accepted.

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

- The certificate stays in your Windows certificate store (**Current User > Personal**), with its key in the TPM. Tenant Lens lists it as **key in TPM**.
- The last line shows the certificate's thumbprint. Entra and Tenant Lens show it too, so you can tell certificates apart.

The certificate works only on this PC: to use Tenant Lens on another PC, create a certificate there and upload it too. When the PC is replaced or reset, the key is gone; delete its certificate from the app registration. Create a new certificate before this one expires.

## 3. Upload the certificate

In the app registration, go to **Certificates & secrets > Certificates > Upload certificate** and upload `%USERPROFILE%\TenantLens\TenantLens.cer`. Do not create a client secret.

## 4. Add the permissions

Tenant Lens lists the permissions for the products your tenant uses when it first starts, and again when you change the products in Settings. That list is the shortest one for your tenant; the table below lists every permission and why it is needed.

1. Go to **API permissions > Add a permission** and add the permissions below as **Application permissions**, only for the tabs you use. For the **WindowsDefenderATP** API, choose **APIs my organization uses** and search for it.
2. Select **Grant admin consent**. Each row should show a green "Granted" status.

Never add a permission that contains `Write`: all of these are read-only, and Tenant Lens never changes anything in the tenant. In the Health check and User checker, a check whose permission is missing shows **n/a** and names the permission, so you can leave out the checks you don't need. On the Cleanup report tab, each option needs only its own permissions.

| API | Permission | Tabs | What Tenant Lens reads with it |
| --- | --- | --- | --- |
| Microsoft Graph | `User.Read.All` | Email hunt, SharePoint access, Cleanup report (inactive users), Health check, User checker | Users: email addresses and aliases, when each account was created and whether it is enabled, licences and sync errors |
| Microsoft Graph | `Group.Read.All` | Email hunt, Intune assignments, SharePoint access, Cleanup report (empty groups), Health check, User checker | Groups, their members and owners, nested groups, dynamic groups and group licensing errors |
| Microsoft Graph | `Directory.Read.All` | SharePoint access | The groups a person is a member of, directly and through nested groups. For an app, Microsoft Graph allows this only with `Directory.Read.All` |
| Microsoft Graph | `Device.Read.All` | Cleanup report (inactive Entra devices), Health check | Entra devices and their last sign-in date |
| Microsoft Graph | `AuditLog.Read.All` | Cleanup report (inactive users), Health check, User checker | Last sign-in dates and MFA registration (Entra ID P1), sign-in logs, password and MFA changes, and apps given new credentials. It can read all sign-in and audit logs |
| Microsoft Graph | `Application.Read.All` | Health check, User checker | App registrations and enterprise apps: expiring secrets and certificates, SAML certificates, high-privilege apps, owners and publishers |
| Microsoft Graph | `DelegatedPermissionGrant.Read.All` | Health check, User checker | Consent given to apps, by admins and by users |
| Microsoft Graph | `Policy.Read.All` | Health check | Conditional Access, security defaults, guest, consent and cross-tenant access settings |
| Microsoft Graph | `RoleManagement.Read.Directory` | Health check, User checker | Admin roles and their holders, also through groups, and PIM |
| Microsoft Graph | `Organization.Read.All`, `OnPremDirectorySynchronization.Read.All` | Health check | Organization profile and contacts, directory sync and password hash sync |
| Microsoft Graph | `Domain.Read.All` | Health check, User checker | Domains and their email DNS records, and which inbox rules forward outside the organization |
| Microsoft Graph | `LicenseAssignment.Read.All`, `ServiceHealth.Read.All`, `ServiceMessage.Read.All` | Health check | Licences and subscriptions, service health and Message center |
| Microsoft Graph | `SecurityEvents.Read.All`, `DirectoryRecommendations.Read.All` | Health check | Secure Score with its improvement actions, and Entra ID recommendations |
| Microsoft Graph | `IdentityRiskyUser.Read.All` | Health check, User checker | Risky users (Entra ID P2) |
| Microsoft Graph | `IdentityRiskyServicePrincipal.Read.All` | Health check | Risky service principals (Workload ID Premium) |
| Microsoft Graph | `DeviceManagementApps.Read.All` | Intune assignments, Health check, User checker | Intune apps, app configuration and protection policies, eBooks and policy sets, with their assignments; app install status |
| Microsoft Graph | `DeviceManagementConfiguration.Read.All` | Intune assignments, Health check, User checker | Configuration profiles, settings catalog, endpoint security and compliance policies, with their assignments and status on devices |
| Microsoft Graph | `DeviceManagementScripts.Read.All` | Intune assignments | Scripts and remediations, with their assignments and contents |
| Microsoft Graph | `DeviceManagementServiceConfig.Read.All` | Intune assignments, Health check | Autopilot and enrollment profiles, Apple tokens and Intune connectors |
| Microsoft Graph | `DeviceManagementManagedDevices.Read.All` | Cleanup report (inactive Intune devices), Health check, User checker | Intune devices: last check-in, compliance, encryption and Defender antivirus state |
| Microsoft Graph | `BitlockerKey.ReadBasic.All`, `DeviceLocalCredential.ReadBasic.All` | Health check | Whether BitLocker keys and Windows LAPS passwords are backed up: key and device IDs only, never the keys or passwords |
| Microsoft Graph | `Sites.Read.All` | SharePoint access | Every site, its libraries, folders and files, and the permissions on each |
| SharePoint | `Sites.Read.All` | SharePoint access | Site admins and members of SharePoint groups, which Microsoft Graph does not provide |
| Microsoft Graph | `SharePointTenantSettings.Read.All` | Health check | Tenant sharing level |
| Microsoft Graph | `ExchangeMessageTrace.Read.All` | User checker | Message trace: senders, recipients, subjects and delivery status, not message content. Needs the setup step below |
| Microsoft Graph | `MailboxSettings.Read` | User checker | Inbox rules and mailbox settings such as automatic replies, not mail |
| Microsoft Graph | `ThreatSubmission.Read.All` | User requests | Emails users reported: subject, sender, recipient, category and verdict, not the content |
| Microsoft Graph | `ConsentRequest.Read.All` | User requests | Requests from users to approve an app, with their reason. They exist only when the [admin consent workflow](https://learn.microsoft.com/entra/identity/enterprise-apps/configure-admin-consent-workflow) is on |
| Microsoft Graph | `EntitlementManagement.Read.All` | User requests | Access package requests and justifications. It can also read every catalog, access package and assignment |
| Microsoft Graph | `SecurityIncident.Read.All` | Health check, User checker | Open Defender XDR incidents |
| Microsoft Graph | `SecurityAlert.Read.All` | User checker | The alerts in each incident, to find the user |
| Microsoft Graph | `SecurityIdentitiesSensors.Read.All` | Health check | Defender for Identity sensor health |
| Microsoft Graph | `eDiscovery.Read.All` | User checker | eDiscovery holds. It can also read cases, searches and results |
| WindowsDefenderATP | `Machine.Read.All` | Health check, User checker | Devices in Defender for Endpoint: onboarding, sensors and isolation |
| WindowsDefenderATP | `Vulnerability.Read.All` | Health check, User checker | Vulnerabilities with known exploits |
| WindowsDefenderATP | `Alert.Read.All` | User checker | Open alerts on the user's devices |
| WindowsDefenderATP | `SecurityRecommendation.Read.All` | Health check | Defender security recommendations |

Application permissions are not limited by Intune roles or scope tags, so the Intune tab sees every item in the tenant. PIM role activation requests are not read: Microsoft allows that only with a ReadWrite permission.

**Message trace needs one setup step in the tenant.** Microsoft's message trace API answers only when the tenant has a service principal for its "Transport Data Platform" app. An admin with Application Administrator or a higher role creates it once, in PowerShell:

```powershell
Install-Module Microsoft.Graph.Applications -Scope CurrentUser
Connect-MgGraph -Scopes "Application.ReadWrite.All"
New-MgServicePrincipal -AppId 8bd644d1-64a1-4d4b-ae52-2e0cbf64e373
```

Without it, the mail check shows n/a with a 401 error.

## 5. Connect

1. In Tenant Lens, select **Settings** (the gear icon at the top right, or **Open Settings** in the welcome message shown at the first start) and enter the Tenant ID and Client ID from step 1.
2. Under **Certificate in the Windows store**, choose **Tenant Lens - expires ... - key in TPM - <thumbprint>** (or your Windows Hello certificate), and select **Save**.
3. Run a query on any tab. In **secure mode**, the default, Tenant Lens connects when the query starts and disconnects when it finishes; there is no Connect button. If you chose **Stay connected** instead, select **Connect** at the top right; it shows **Connected** when the tenant accepts the certificate.

If no certificate is chosen yet, the first query asks for one. Tenant Lens saves only the certificate's thumbprint. It never gets the key: it asks Windows to sign with it. With a Windows Hello certificate, Windows asks for your PIN, face or fingerprint at each connection: in secure mode before every query, and during a long query about once an hour.

## 6. Limit the risk

- Keep **secure mode** on (**Settings > Connection**, the default): Tenant Lens keeps no connection or token between queries.
- Protect your Windows account with Windows Hello and lock the PC when you leave it: programs running as your account can use a TPM key.
- Add only the permissions for the tabs you use, and remove a tab's permissions when you stop using it.
- Review the app's sign-ins under **Entra ID > Monitoring & health > Sign-in logs > Service principal sign-ins**.
- If you have Microsoft Entra Workload ID, create a Conditional Access policy for workload identities that allows this app only from your organization's network.
- Replace the certificate before it expires. When a PC is retired or no longer runs Tenant Lens, delete its certificate from the app registration and from the PC: `Remove-Item Cert:\CurrentUser\My\<thumbprint> -DeleteKey`.

## Check the setup

| Check | Expected result |
| --- | --- |
| **Settings > Certificate in the Windows store** | Your certificate is listed, marked **key in TPM** or **Windows Hello** |
| Run a query on each tab you set up | Results appear, without a "could not be read" warning or an n/a that names a missing permission |

If something does not work:

| Problem | What to check |
| --- | --- |
| A certificate is missing from **Certificate in the Windows store** | Tenant Lens lists only certificates of your own Windows account (**Current User > Personal**) whose key is in the TPM or protected by Windows Hello, and that have not expired |
| "The certificate could not be used: ... no longer in your Windows certificate store" | The certificate was deleted, or belongs to another Windows account or PC. Choose another one in Settings |
| "The certificate's key is neither in the TPM nor protected by Windows Hello" | The key is kept in software without Windows Hello. Choose a certificate from step 2 in Settings |
| "The operation was canceled by the user" | The Windows Hello prompt was cancelled. Run the query again |
| `AADSTS700027` | The certificate uploaded to the app registration is not the one chosen in Tenant Lens |
| `AADSTS700016` or `AADSTS90002` | The Client ID or Tenant ID in Settings is wrong |
| `403` or "Insufficient privileges" | An application permission from step 4 is missing, or admin consent was not granted |
| Cleanup report: "Users: 403 ... premium license" | Sign-in dates need a Microsoft Entra ID P1 or P2 licence in the tenant. The other Cleanup report options still work |
| "Site admins could not be read" or "members of SharePoint group could not be read", with `401 ... invalid_client` | Admin consent for the **SharePoint** application permission is missing, or it was added as Delegated instead of Application |
| The same message without `401` | The members of that SharePoint group are hidden from others |
| Still failing after you fixed a permission | Permission changes can take a few minutes. In secure mode, run the query again; with **Stay connected**, disconnect and connect again |
