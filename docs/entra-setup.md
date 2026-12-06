# Secure Entra ID setup

How to prepare a Microsoft Entra ID tenant for Tenant Lens, with access limited to the people who need it.

The app signs users in through the Windows account broker (Web Account Manager, WAM) and uses **delegated** permissions, so it can only read what both the app and the signed-in user are allowed to read. It needs no client secret or certificate. Do not create one.

Menu names in the admin centers can change slightly over time.

## Before you start

You need:

- An account that can create groups and app registrations, grant admin consent for Microsoft Graph, assign Intune roles and manage Conditional Access. Use it only for this setup, not for running the app.
- Microsoft Entra ID P1 or higher to assign a group to the app (step 3) and to use Conditional Access (step 5). Without it, assign users individually and skip step 5.

Create a security group for the people who will use the app:

1. In the [Entra admin center](https://entra.microsoft.com), go to **Groups > All groups > New group**.
2. Choose the type **Security** and a name, for example `SG-TenantLens-Users`.
3. Add the users as direct members. Nested groups do not work for app assignment.

Preferably, add accounts that have no other admin roles. Roles add up, so a read-only role does not limit an account that is also an administrator.

## 1. Register the app

1. Go to **App registrations > New registration** and enter a name, for example `Tenant Lens`.
2. Under **Supported account types**, choose the single-tenant option (this organization only).
3. Leave **Redirect URI** empty and select **Register**.
4. Copy the **Application (client) ID** and **Directory (tenant) ID** from the overview page. You enter them in Tenant Lens.
5. Open **Authentication**. On the **Redirect URI configuration** tab, select **Add Redirect URI**, choose **Mobile and desktop applications** and enter this custom redirect URI, with your own client ID at the end:

   ```
   ms-appx-web://microsoft.aad.brokerplugin/<client ID>
   ```

   It must be the only redirect URI in the list.
6. On the **Supported accounts** tab, check that only your organization is allowed (single tenant).
7. On the **Settings** tab, set **Allow public client flows** to **No** (off) and save. This blocks device code sign-in, which is often used in phishing. Tenant Lens does not need it.

In the older version of the Authentication page, the same settings are on one page without tabs.

### Upgrading from browser sign-in

Earlier versions of Tenant Lens signed in through the browser and used the redirect URI `http://localhost`. To move an existing app registration to Windows sign-in:

1. Add the `ms-appx-web://` redirect URI as described above, and keep `http://localhost` for now.
2. Update Tenant Lens and run a search on each tab you use. A Windows account window should open instead of the browser.
3. When everyone has the new version, select `http://localhost` in the list and delete it. Earlier versions can no longer sign in after this.
4. Restart Tenant Lens and search again to confirm that sign-in still works.

## 2. Add the permissions

1. In the app registration, go to **API permissions > Add a permission > Microsoft Graph > Delegated permissions**.
2. Add the permissions for the tabs you will use:

   | Permission | Email search | Intune assignments |
   | --- | :---: | :---: |
   | `User.Read.All` | ✔ | |
   | `Directory.Read.All` | ✔ | |
   | `Group.Read.All` | ✔ | ✔ |
   | `DeviceManagementApps.Read.All` | | ✔ |
   | `DeviceManagementConfiguration.Read.All` | | ✔ |
   | `DeviceManagementScripts.Read.All` | | ✔ |
   | `DeviceManagementServiceConfig.Read.All` | | ✔ |

3. Select **Grant admin consent**.

Do not add **Application** permissions or any permission that contains `Write`.

## 3. Limit who can sign in

1. Go to **Enterprise apps > All applications** and open the app.
2. Under **Users and groups > Add user/group**, assign `SG-TenantLens-Users`.
3. Under **Properties**, set **Assignment required?** to **Yes** and save.

## 4. Give users read-only Intune access

Skip this step if you only use Email search, or if the users already have a role that can read Intune.

1. In the [Intune admin center](https://intune.microsoft.com), go to **Tenant administration > Roles > All roles > Read Only Operator > Assignments > Assign**.
2. Under **Admin Groups**, add `SG-TenantLens-Users`.
3. Under **Scope Groups**, choose all users and all devices.
4. If you use scope tags, include every tag these users should see. Items with other tags are missing from the results.

Email search normally needs no role, because member accounts can read users and groups by default. If your tenant restricts this, assign the Entra role **Directory Readers**.

## 5. Require MFA and a compliant device

> [!WARNING]
> Conditional Access usually cannot target a desktop app like this one on its own. This policy applies to **everything** the members of the group sign in to, and a mistake can lock them out.

Before you create the policy:

- Make sure you have an emergency access account to exclude from it.
- Check that the users' devices show as **Compliant** in Intune.
- If the tenant uses security defaults, they must be turned off before a policy can be enabled. They protect all users, so prepare replacement policies first, such as MFA for everyone.

Then:

1. In the Entra admin center, go to **Conditional Access > Policies > New policy**.
2. **Users:** include `SG-TenantLens-Users` and exclude the emergency access account.
3. **Target resources:** choose **All resources**.
4. **Grant:** select **Require multifactor authentication**, **Require device to be marked as compliant** and **Require all the selected controls**.
5. Set the policy to **Report-only** and create it.
6. After a few days of normal use, check the **Report-only** results in the sign-in logs. If they are as expected, turn the policy **On**.

Tenant Lens signs in through Windows, which can prove that the device is compliant if it is joined to or registered with your tenant. No browser setup is needed for the app.

## 6. Check the setup

Restart Tenant Lens before each check, because it keeps the sign-in until it is closed.

| Check | Expected result |
| --- | --- |
| A group member searches on each tab you set up | Results appear without a "could not be read" warning |
| Someone outside the group signs in | Sign-in is refused, usually with `AADSTS50105` |

If something does not work:

| Problem | What to check |
| --- | --- |
| Sign-in asks for admin approval | Admin consent is missing for a permission (step 2) |
| `AADSTS50105` for someone who should have access | They are not a direct member of the assigned group (step 3) |
| `AADSTS50011` | The `ms-appx-web://` redirect URI is missing, has the wrong client ID or is under the wrong platform (step 1) |
| "Could not be read" warnings or missing Intune items | The Intune role, scope groups or scope tags (step 4). If Read Only Operator does not cover an area, use a custom read-only role |

## Keep it secure

- Review the members of the group regularly and remove anyone who no longer needs access.
- If access is only needed occasionally, Privileged Identity Management (PIM) for Groups can make membership temporary. It requires Entra ID P2 or Entra ID Governance.
- When the app is no longer used, delete the app registration and remove the Intune role assignment and the Conditional Access policy.
