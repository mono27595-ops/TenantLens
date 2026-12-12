# Secure Entra ID setup

How to prepare a Microsoft Entra ID tenant for Tenant Lens, with the risk kept as small as possible.

No user signs in to Tenant Lens. It signs in as the app itself, with a certificate and **application** permissions, and reads the tenant through Microsoft Graph and SharePoint. It needs no client secret and no redirect URI. Never create a client secret.

> [!WARNING]
> Whoever has the certificate's `.pfx` file **and** its password can read everything the app registration's permissions allow, across the whole tenant, without signing in as a user. MFA, Conditional Access for users and app assignment do not apply to it. Protect the file and its password like an admin password.
>
> What that is depends on the tabs you set up in [step 4](#4-add-the-permissions):
>
> - **Email search:** every user's profile, and every group with its members and conversations.
> - **Intune assignments:** every group, and every Intune app, policy, profile and script, including the contents of scripts.
> - **SharePoint access:** every user, group and other directory object, and every file on every SharePoint site and OneDrive. Tenant Lens reads only permissions, not file contents, but these permissions allow both.
>
> Adding only the permissions for the tabs you use limits what a stolen certificate can read.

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

Run this in PowerShell (no admin rights needed) and enter a long, unique password when asked:

```powershell
$folder = "$env:USERPROFILE\TenantLens"
New-Item -ItemType Directory -Force $folder | Out-Null
$cert = New-SelfSignedCertificate -Subject "CN=Tenant Lens" -CertStoreLocation Cert:\CurrentUser\My `
    -KeySpec Signature -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -NotAfter (Get-Date).AddMonths(6)
$password = Read-Host -AsSecureString "Password for the .pfx file"
Export-PfxCertificate -Cert $cert -FilePath "$folder\TenantLens.pfx" -Password $password | Out-Null
Export-Certificate -Cert $cert -FilePath "$folder\TenantLens.cer" | Out-Null
Remove-Item $cert.PSPath -DeleteKey
```

It creates a certificate valid for 6 months and saves it in `%USERPROFILE%\TenantLens`, a folder only your account can read:

- `TenantLens.pfx` holds the private key, protected by the password. This is the file you choose in Tenant Lens. Keep it on this PC only: never email it or put it in a shared or synced folder or a Git repository.
- `TenantLens.cer` holds only the public key, which you upload in the next step. It is not secret.

Windows can only create a certificate inside its certificate store, so the script creates it there, exports it, and the last line removes it again together with its private key (`-DeleteKey`). The `.pfx` file is then the only copy of the key. The short lifetime limits the damage if the file and password are ever stolen. Create a new certificate before it expires.

## 3. Upload the certificate

In the app registration, go to **Certificates & secrets > Certificates > Upload certificate** and upload `%USERPROFILE%\TenantLens\TenantLens.cer`. Do not create a client secret.

## 4. Add the permissions

1. Go to **API permissions > Add a permission** and add these as **Application permissions** for the tabs you will use:

   | API | Permission | Email search | Intune assignments | SharePoint access |
   | --- | --- | :---: | :---: | :---: |
   | Microsoft Graph | `User.Read.All` | ✔ | | ✔ |
   | Microsoft Graph | `Group.Read.All` | ✔ | ✔ | ✔ |
   | Microsoft Graph | `Directory.Read.All` | | | ✔ |
   | Microsoft Graph | `DeviceManagementApps.Read.All` | | ✔ | |
   | Microsoft Graph | `DeviceManagementConfiguration.Read.All` | | ✔ | |
   | Microsoft Graph | `DeviceManagementScripts.Read.All` | | ✔ | |
   | Microsoft Graph | `DeviceManagementServiceConfig.Read.All` | | ✔ | |
   | Microsoft Graph | `Sites.Read.All` | | | ✔ |
   | SharePoint | `Sites.Read.All` | | | ✔ |

2. Remove any **Delegated** permissions. Tenant Lens no longer uses them.
3. Select **Grant admin consent**. Each row should show a green "Granted" status.

Add only the permissions for the tabs you need, and never one that contains `Write`. All of them are read-only: Tenant Lens never changes anything in the tenant.

### Why each permission is needed

| Permission | What Tenant Lens reads with it |
| --- | --- |
| Graph `User.Read.All` | **Email search:** finds users whose email address, alias (`proxyAddresses`, `otherMails`) or UPN is the searched address. **SharePoint access:** finds the person by UPN, email address or object ID. |
| Graph `Group.Read.All` | **Email search:** finds groups whose email address or alias is the searched address. **Intune assignments:** finds the group by name or object ID, and suggests similar names when none matches. **SharePoint access:** reads which groups each of the person's groups belongs to, to show nested membership. |
| Graph `Directory.Read.All` | **SharePoint access:** lists the groups the person is a member of, directly and through nested groups. With application permissions, Microsoft Graph allows this only with `Directory.Read.All`. |
| Graph `DeviceManagementApps.Read.All` | **Intune assignments:** apps, app configuration and app protection policies, iOS provisioning profiles, eBooks and policy sets, with their assignments. |
| Graph `DeviceManagementConfiguration.Read.All` | **Intune assignments:** configuration profiles, settings catalog, administrative templates, endpoint security, BIOS configuration, compliance policies and Windows update profiles, with their assignments. |
| Graph `DeviceManagementScripts.Read.All` | **Intune assignments:** PowerShell scripts, remediations, macOS shell scripts and custom attributes, with their assignments. |
| Graph `DeviceManagementServiceConfig.Read.All` | **Intune assignments:** Autopilot profiles, enrollment configurations, Apple enrollment profiles, terms and conditions and Company Portal branding, with their assignments. |
| Graph `Sites.Read.All` | **SharePoint access:** lists every site, its document libraries, folders and files, and the permissions on each. |
| SharePoint `Sites.Read.All` | **SharePoint access:** reads each site's admins and the members of its SharePoint groups. Microsoft Graph does not provide them, so Tenant Lens reads them through the SharePoint API. |

> [!NOTE]
> Application permissions are not limited by Intune roles or scope tags, so the Intune tab sees every item in the tenant.

## 5. Connect

1. In Tenant Lens, select **Settings** (the gear icon at the top right, or **Open Settings** in the welcome message shown at the first start), enter the Tenant ID and Client ID from step 1, choose `TenantLens.pfx` under **Certificate file** and select **Save**.
2. Select **Connect** and enter the certificate's password. The button shows **Connected** when the tenant accepts the certificate.

The password is never saved. Tenant Lens asks for it at every connection, and keeps the certificate's key in memory only until you disconnect or close the app.

## 6. Limit the risk

- Use the certificate only on the admin's own PC, and only for this app.
- If you have Microsoft Entra Workload ID, create a Conditional Access policy for workload identities that allows this app only from your organization's network.
- Review the app's sign-ins under **Sign-in logs > Service principal sign-ins**.
- When Tenant Lens is not needed for a while, delete the certificate from the app registration and add it again when needed.
- To remove a tab's access, delete its permissions from the app registration (step 4).

## Upgrading from an earlier version

Earlier versions signed users in with delegated permissions and used the certificate only for the SharePoint access tab. To move an existing app registration:

1. Add the application permissions of step 4 and grant admin consent.
2. Remove the delegated permissions and every redirect URI (`ms-appx-web://...` and `http://localhost`).
3. If you have no certificate yet, follow steps 2 and 3. An existing Tenant Lens certificate keeps working.
4. The user group assigned to the app, the Intune role assignment and the Conditional Access policy made for Tenant Lens users are no longer used by Tenant Lens. Remove them if nothing else needs them.
5. Earlier versions of this guide removed the certificate from the Windows certificate store but left a copy of its private key on the PC. Create a new certificate with steps 2 and 3, then delete the old one from the app registration under **Certificates & secrets**.
6. Earlier versions of this guide also listed `Directory.Read.All` for email search. Only the SharePoint access tab needs it. If you don't use that tab, remove `Directory.Read.All`.

Tenant Lens removes the certificate password saved by earlier versions from its settings file the first time it starts.

## Check the setup

| Check | Expected result |
| --- | --- |
| Select **Connect** and enter the password | The button shows **Connected** |
| Search on each tab you set up | Results appear without a "could not be read" warning |

If something does not work:

| Problem | What to check |
| --- | --- |
| "The certificate could not be opened" | The password is wrong, the file is a `.cer` file instead of the `.pfx` file, or the certificate has expired |
| `AADSTS700027` | The certificate uploaded to the app registration is not the one chosen in Tenant Lens |
| `AADSTS700016` or `AADSTS90002` | The Client ID or Tenant ID in Settings is wrong |
| `403` or "Insufficient privileges" | An application permission from step 4 is missing, or admin consent was not granted |
| "Site admins could not be read" or "members of SharePoint group could not be read", with `401 ... invalid_client` | Admin consent for the **SharePoint** application permission is missing, or it was added as Delegated instead of Application |
| The same message without `401` | The members of that SharePoint group are hidden from others |
| Still failing after you fixed a permission | Tenant Lens keeps a token for about an hour. Disconnect, then connect again |

## Keep it secure

- Replace the certificate before it expires, and delete the old one from the app registration.
- When the app is no longer used, delete the app registration and the `.pfx` file.
