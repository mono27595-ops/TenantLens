# Secure Entra ID setup

How to prepare a Microsoft Entra ID tenant for Tenant Lens, with the risk kept as small as possible.

No user signs in to Tenant Lens. It signs in as the app itself, with a certificate and **application** permissions, and reads the tenant through Microsoft Graph, SharePoint and the Defender for Endpoint API. It needs no client secret and no redirect URI. Never create a client secret.

> [!WARNING]
> The certificate lets Tenant Lens read everything its permissions allow, across the whole tenant, without a user sign-in, MFA or Conditional Access. Its key cannot be copied off the PC, but programs running as your Windows account can use it, so protect the account with Windows Hello and lock the PC when you leave it. Add only the permissions for the tabs you use.

Menu names in the admin centers can change slightly over time.

## Before you start

You need an account that can create app registrations and grant admin consent for Microsoft Graph, SharePoint and, if you use Defender for Endpoint, WindowsDefenderATP. Use it only for this setup, not for running the app.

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
2. Check Windows Hello: in **Settings > Accounts > Sign-in options**, **PIN (Windows Hello)** (or face or fingerprint) must be set up for your account. If not, set it up there. Tenant Lens asks for Windows Hello before it signs in with the TPM key, and does not connect without it.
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

Tenant Lens lists the permissions for the products your tenant uses when it first starts, and again when you change the products in Settings. That list is the shortest one for your tenant; the table below lists every permission for each tab.

1. Go to **API permissions > Add a permission** and add the permissions below as **Application permissions**, only for the tabs you use. For the **WindowsDefenderATP** API, choose **APIs my organization uses** and search for it.
2. Select **Grant admin consent**. Each row should show a green "Granted" status.

Never add a permission that contains `Write`: all of these are read-only, and Tenant Lens never changes anything in the tenant. In the Tenant check and User checker, a check whose permission is missing shows **n/a** and names the permission, so you can leave out the checks you don't need.

[Features](features.md) explains, in the **Permissions** part of each tab, why each permission is needed.

| API | Permission | Email hunt | Intune assignments | SharePoint access | SharePoint storage | Cleanup report | User requests | Tenant check | User checker |
| --- | --- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Microsoft Graph | `User.Read.All` | ✔ |  | ✔ |  | ✔ |  | ✔ | ✔ |
| Microsoft Graph | `Group.Read.All` | ✔ | ✔ | ✔ |  | ✔ |  | ✔ | ✔ |
| Microsoft Graph | `Directory.Read.All` |  |  | ✔ |  |  |  |  |  |
| Microsoft Graph | `Device.Read.All` |  |  |  |  | ✔ |  | ✔ |  |
| Microsoft Graph | `AuditLog.Read.All` |  |  |  |  | ✔ |  | ✔ | ✔ |
| Microsoft Graph | `Application.Read.All` |  |  |  |  |  |  | ✔ | ✔ |
| Microsoft Graph | `DelegatedPermissionGrant.Read.All` |  |  |  |  |  |  | ✔ | ✔ |
| Microsoft Graph | `Policy.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `RoleManagement.Read.Directory` |  |  |  |  |  |  | ✔ | ✔ |
| Microsoft Graph | `Organization.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `OnPremDirectorySynchronization.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `Domain.Read.All` |  |  |  |  |  |  | ✔ | ✔ |
| Microsoft Graph | `LicenseAssignment.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `ServiceHealth.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `ServiceMessage.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `SecurityEvents.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `DirectoryRecommendations.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `IdentityRiskyUser.Read.All` |  |  |  |  |  |  | ✔ | ✔ |
| Microsoft Graph | `IdentityRiskyServicePrincipal.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `DeviceManagementApps.Read.All` |  | ✔ |  |  |  |  | ✔ | ✔ |
| Microsoft Graph | `DeviceManagementConfiguration.Read.All` |  | ✔ |  |  |  |  | ✔ | ✔ |
| Microsoft Graph | `DeviceManagementScripts.Read.All` |  | ✔ |  |  |  |  |  |  |
| Microsoft Graph | `DeviceManagementServiceConfig.Read.All` |  | ✔ |  |  |  |  | ✔ |  |
| Microsoft Graph | `DeviceManagementManagedDevices.Read.All` |  |  |  |  | ✔ |  | ✔ | ✔ |
| Microsoft Graph | `BitlockerKey.ReadBasic.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `DeviceLocalCredential.ReadBasic.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `Sites.Read.All` |  |  | ✔ | ✔ |  |  |  | ✔ |
| SharePoint | `Sites.Read.All` |  |  | ✔ |  |  |  |  |  |
| Microsoft Graph | `SharePointTenantSettings.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `ExchangeMessageTrace.Read.All` |  |  |  |  |  |  |  | ✔ |
| Microsoft Graph | `MailboxSettings.Read` |  |  |  |  |  |  |  | ✔ |
| Microsoft Graph | `ThreatSubmission.Read.All` |  |  |  |  |  | ✔ |  |  |
| Microsoft Graph | `ConsentRequest.Read.All` |  |  |  |  |  | ✔ |  |  |
| Microsoft Graph | `EntitlementManagement.Read.All` |  |  |  |  |  | ✔ |  |  |
| Microsoft Graph | `SecurityIncident.Read.All` |  |  |  |  |  |  | ✔ | ✔ |
| Microsoft Graph | `SecurityAlert.Read.All` |  |  |  |  |  |  |  | ✔ |
| Microsoft Graph | `SecurityIdentitiesSensors.Read.All` |  |  |  |  |  |  | ✔ |  |
| Microsoft Graph | `eDiscovery.Read.All` |  |  |  |  |  |  |  | ✔ |
| WindowsDefenderATP | `Machine.Read.All` |  |  |  |  |  |  | ✔ | ✔ |
| WindowsDefenderATP | `Vulnerability.Read.All` |  |  |  |  |  |  | ✔ | ✔ |
| WindowsDefenderATP | `Alert.Read.All` |  |  |  |  |  |  |  | ✔ |
| WindowsDefenderATP | `SecurityRecommendation.Read.All` |  |  |  |  |  |  | ✔ |  |

If you use SharePoint access, its `Directory.Read.All` also covers what `User.Read.All`, `Group.Read.All`, `Device.Read.All`, `Application.Read.All`, `DelegatedPermissionGrant.Read.All`, `Organization.Read.All`, `Domain.Read.All` and `LicenseAssignment.Read.All` allow, so you can leave those out. The list Tenant Lens shows does this for you.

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
3. Run a query on any tab. In **secure mode**, the default, Tenant Lens connects when the query starts and disconnects when it finishes; there is no Connect button. If you chose **Stay connected** instead, select **Connect** at the top right or just run a query; the button shows **Connected** when the tenant accepts the certificate.

Each connection starts with a Windows Hello prompt (PIN, face or fingerprint): in secure mode before every query, with **Stay connected** once per connection. With a TPM certificate, Tenant Lens shows it; with a Windows Hello certificate, Windows shows it when the key is used.

If no certificate is chosen yet, the first query asks for one. Tenant Lens saves only the certificate's thumbprint. It never gets the key: it asks Windows to sign with it.

## 6. Limit the risk

- Keep **secure mode** on (**Settings > Connection**, the default): Tenant Lens keeps no connection or token between queries.
- Lock the PC when you leave it. Tenant Lens asks for Windows Hello before it uses a TPM key, but other programs running as your Windows account could use the key without asking.
- Add only the permissions for the tabs you use, and remove a tab's permissions when you stop using it.
- Review the app's sign-ins under **Entra ID > Monitoring & health > Sign-in logs > Service principal sign-ins**.
- If you have Microsoft Entra Workload ID, create a Conditional Access policy for workload identities that allows this app only from your organization's network.
- Replace the certificate before it expires. When a PC is retired or no longer runs Tenant Lens, delete its certificate from the app registration and from the PC: `Remove-Item Cert:\CurrentUser\My\<thumbprint> -DeleteKey`.

## Check the setup

| Check | Expected result |
| --- | --- |
| **Settings > Certificate in the Windows store** | Your certificate is listed, marked **key in TPM** or **Windows Hello** |
| Run a query on each tab you set up | Results appear without a "could not be read" warning. An n/a that names a missing permission is expected only for checks you chose to leave out |

If something does not work:

| Problem | What to check |
| --- | --- |
| A certificate is missing from **Certificate in the Windows store** | Tenant Lens lists only certificates of your own Windows account (**Current User > Personal**) whose key is in the TPM or protected by Windows Hello, and that have not expired |
| "The certificate could not be used: ... no longer in your Windows certificate store" | The certificate was deleted, or belongs to another Windows account or PC. Choose another one in Settings |
| "The certificate's key is neither in the TPM nor protected by Windows Hello" | The key is kept in software without Windows Hello. Choose a certificate from step 2 in Settings |
| "Windows Hello was cancelled, so Tenant Lens did not connect" | Run the query again and confirm with your PIN, face or fingerprint |
| "Tenant Lens connects only after Windows Hello confirms it's you…" | Windows Hello is not set up for your account, has no device, or is turned off by policy. Set it up in **Settings > Accounts > Sign-in options** |
| `AADSTS700027` | The certificate uploaded to the app registration is not the one chosen in Tenant Lens |
| `AADSTS700016` or `AADSTS90002` | The Client ID or Tenant ID in Settings is wrong |
| `403` or "Insufficient privileges" | An application permission from step 4 is missing, or admin consent was not granted |
| Cleanup report: "Users: 403 ... premium license" | Sign-in dates need a Microsoft Entra ID P1 or P2 licence in the tenant. The other Cleanup report options still work |
| "Site admins could not be read" or "members of SharePoint group could not be read", with `401 ... invalid_client` | Admin consent for the **SharePoint** application permission is missing, or it was added as Delegated instead of Application |
| The same message without `401` | The members of that SharePoint group are hidden from others |
| Still failing after you fixed a permission | Permission changes can take a few minutes. In secure mode, run the query again; with **Stay connected**, disconnect and connect again |
