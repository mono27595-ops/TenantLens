# Features

What each tab of Tenant Lens does, what it reads from the tenant, and what its results mean.

Every tab only reads. Tenant Lens reads Microsoft Graph, SharePoint and the Defender for Endpoint API with GET requests only, and never changes anything in the tenant. The SharePoint access tab sends its GET requests in groups, inside Graph `$batch` requests, which hold nothing else. The permissions each tab needs are listed in the [setup guide](entra-setup.md#4-add-the-permissions).

## Before you search

- Just run the search: Tenant Lens connects first when it is not connected (see [Secure mode](#secure-mode)). A search started while another tab is still connecting waits for that connection.
- Spaces, line breaks and invisible characters copied along with a value (such as zero-width spaces) are removed before the search, and the field shows the cleaned value.
- Values that cannot be a valid address, name or ID are rejected before anything is sent to the tenant.
- Press **Enter** in a search box to search.

## Certificate

Tenant Lens signs in with the certificate of its app registration, from your Windows certificate store, whose private key is protected (setup in [Secure Entra ID setup, step 2](entra-setup.md#2-create-the-certificate)):

- **Key in TPM** (recommended): the key is in the PC's TPM and can never leave it. Before Tenant Lens signs in with it, it asks you to confirm with Windows Hello (PIN, face or fingerprint): in secure mode before every query, with **Stay connected** once per connection. Without Windows Hello, or when you cancel, it does not connect.
- **Windows Hello**: the key is kept by Windows Hello, so Windows itself asks for your PIN, face or fingerprint each time the key is used, and Tenant Lens adds no prompt of its own.

Choose it under **Settings > Certificate in the Windows store**. The list shows only certificates of your Windows account with such a key that have not expired, TPM keys first, each with its expiry date, protection and thumbprint. If none is chosen yet, the first query asks for one.

Connecting needs no password, and Tenant Lens never gets the key: it only asks Windows to sign with it. When queries on several tabs start together, they share one connection and one Windows Hello prompt. Only the certificate's thumbprint is saved. `.pfx` files are not supported.

## Secure mode

At the first start, after the products, Tenant Lens asks how long a connection should last:

- **Secure mode** (the default): every query connects when it starts and disconnects when it finishes, and Tenant Lens forgets the sign-in and its tokens. There is no Connect button. When queries on several tabs run at the same time, it disconnects after the last one finishes, so none is cut off.
- **Stay connected**: select **Connect** at the top right once, or just run a query, and Tenant Lens stays connected until you select **Connected > Disconnect** or close the app.

Secure mode keeps no token in memory between queries, so an unattended PC holds no open connection to the tenant. Change it in **Settings > Connection**; turning it on there ends an open connection at once.

## Products

At the first start, Tenant Lens asks which Microsoft products the tenant uses: Entra ID P1 and P2, Workload ID Premium, Entra Connect or Cloud Sync, Intune, SharePoint and OneDrive, Exchange Online, Defender for Endpoint, Defender XDR incidents, Defender for Identity and Purview eDiscovery. Microsoft Entra ID is always included.

- Tabs, Cleanup report options, Tenant check areas and checks for products you do not choose are hidden and never run. For example, without Intune the Intune assignments tab and every device check are hidden; without SharePoint and OneDrive, the SharePoint access and SharePoint storage tabs are.
- After you choose, Tenant Lens lists the permissions the app registration needs for those products, and can copy the list. It asks only for the least-privileged permissions: `Directory.Read.All` is listed only when you choose SharePoint and OneDrive, because the SharePoint access tab needs it; otherwise narrower directory permissions are listed instead.
- Change the products in **Settings**. Tenant Lens then shows the updated list of permissions.

## Working with results

These work the same way on every tab:

- **Sort:** click a column name to sort by it, A to Z. Click it again to sort Z to A. Sizes sort by the real size, so 922 GB comes before 1.5 TB. Results that arrive while a search is still running go straight to their sorted place.
- **Resize:** drag the line between two column names to change a column's width.
- **Export to Excel:** saves the results, in the order shown, to an `.xlsx` file named `Tenant Lens - <tab> - <date and time>`. The export has extra columns the table does not show: **Object ID** on Email hunt, **Group name** on Intune assignments, **URL** on SharePoint access, and **Size in bytes** and **URL** on SharePoint storage. Every cell is saved as text, so nothing in the results can run as a formula when the file is opened.
- **Status line:** under the results, it shows how many results were found, or why the search failed.
- **Warnings:** on Intune assignments, SharePoint access, SharePoint storage, Cleanup report and User requests, when part of the tenant could not be read, a warning bar above the results says which part and why. The remaining results are still shown, but may be incomplete. Email hunt has no partial results: if a query fails, the status line shows the error.

> [!WARNING]
> Exported files can contain sensitive tenant data: names and email addresses, group memberships, Intune configuration, and the locations of files and who can open them. Tenant Lens keeps data on your PC, but an exported file is no longer under its control. Save exports only where other people cannot read them, share them only with people allowed to see that data, and delete them when no longer needed.

## Email hunt

Finds every user and group that uses an email address, as its primary address or as an alias. This is useful when an address is "already in use" and the admin centers do not say by whom.

**Enter:** a full email address, such as `jane.doe@contoso.com`.

**What is searched:** five queries to Microsoft Graph (v1.0):

| Objects | Property | Matches |
| --- | --- | --- |
| Users | `mail`, `userPrincipalName` | The primary email address or the sign-in name |
| Users | `proxyAddresses` | Exchange addresses, primary (`SMTP:`) and alias (`smtp:`) |
| Users | `otherMails` | The user's additional email addresses |
| Groups | `mail` | The group's primary email address |
| Groups | `proxyAddresses` | The group's Exchange addresses, primary and alias |

**Results:**

| Column | Meaning |
| --- | --- |
| Type | User or Group |
| Display Name | The object's name in Entra ID |
| Account / UPN | The user's UPN, or the group's email address |
| Matched As | How the object uses the address (see below) |

**Matched As** values:

| Value | Meaning |
| --- | --- |
| Primary mail | The user's primary email address (`mail`) |
| Primary (group mail) | The group's primary email address |
| Primary UPN | The user's sign-in name |
| Primary (proxy SMTP) | The primary Exchange address (`SMTP:` in `proxyAddresses`) |
| Alias (proxy smtp) | A secondary Exchange address (`smtp:` in `proxyAddresses`) |
| Alias (otherMails) | One of the user's additional email addresses |

An object found by several queries is listed once. If it uses the address as an alias in more than one way, all of them are shown, separated by commas. A primary match replaces any alias matches.

**Limits:**

- Only users and groups are searched, not mail contacts or public folders.
- The address must be complete: parts of an address do not match.

### Permissions

- **`User.Read.All`**: finds users whose email address, alias (`proxyAddresses`, `otherMails`) or UPN is the searched address.
- **`Group.Read.All`**: finds groups whose email address or alias is the searched address.

## Intune assignments

Lists every Intune item assigned to one group. The Intune admin center shows assignments per item, not per group, so without this tab you would have to open every policy and app.

**Enter:** the group's full name (letter case does not matter) or its object ID.

### Finding the group

1. An object ID finds that group.
2. A name finds every group with exactly that name. Group names are not unique in Entra ID, so when several groups share the name, all of them are searched, and the status line says how many.
3. If no group has exactly that name, Tenant Lens looks for groups whose names start with the text, or contain its words. If one of them differs only in spaces, dash characters (`-`, `–`, `—`, `−`) or letter case, it is used, and the status line says that its name is written differently. Names copied from documents and emails often differ this way without it being visible.
4. Otherwise the search stops and suggests up to five similar group names.

### What is searched

The tab reads each of these areas through the Microsoft Graph **beta** API, four at a time, with their assignments:

| Area | Result type |
| --- | --- |
| Apps | App |
| App configuration | App configuration (devices), App configuration (apps) |
| App protection | App protection (iOS), (Android) and (Windows) |
| Apple | iOS provisioning profile, Apple enrollment profile |
| Other app items | eBook, Policy set |
| Device configuration | Configuration profile, Settings catalog / security, Administrative template, BIOS configuration |
| Endpoint security | Endpoint security (legacy). Newer endpoint security policies are listed as Settings catalog / security. |
| Compliance | Compliance policy, Compliance policy (Linux) |
| Scripts | PowerShell script, Remediation, Shell script, macOS custom attribute |
| Windows updates | Feature update, Quality update (expedite), Quality update policy, Driver update |
| Enrollment | Autopilot profile, Enrollment configuration, Terms and conditions, Company Portal branding |

The full list is `Areas` in [`Services/IntuneAssignmentService.cs`](../src/TenantLens/Services/IntuneAssignmentService.cs).

### Results

| Column | Meaning |
| --- | --- |
| Type | The kind of Intune item, from the table above |
| Name | The item's name in Intune |
| Object ID | The item's ID, to find it in the admin center or in Graph |
| Assignment | How it is assigned to the group (see below) |

**Assignment** is built from up to three parts:

- **Included** or **Excluded**: whether the group is in the item's included or excluded groups.
- For apps, the install intent: **Required**, **Available**, **Uninstall** or **Available without enrollment**.
- **include filter** or **exclude filter**: an assignment filter narrows the assignment to some of the group's devices or users.

For example, `Included · Required · exclude filter`.

### Limits

- Only assignments made **directly** to the group are listed. Assignments to a parent group, to **All users** or to **All devices** are not.
- The Graph beta API can change without notice. It is used because several Intune item types are not available in v1.0.
- Application permissions are not limited by Intune roles or scope tags, so every item in the tenant is searched.
- If an area cannot be read, the warning bar names it with the error, and the other areas are still shown. When Graph is busy (throttling), each request is retried up to four times first.

### Permissions

- **`Group.Read.All`**: finds the group by name or object ID, and suggests similar names when none matches.
- **`DeviceManagementApps.Read.All`**: apps, app configuration and app protection policies, iOS provisioning profiles, eBooks and policy sets, with their assignments.
- **`DeviceManagementConfiguration.Read.All`**: configuration profiles, settings catalog, administrative templates, endpoint security, compliance policies and Windows update profiles, with their assignments.
- **`DeviceManagementScripts.Read.All`**: PowerShell scripts, remediations, macOS shell scripts and custom attributes, with their assignments. It can also read the contents of scripts.
- **`DeviceManagementServiceConfig.Read.All`**: Autopilot profiles, enrollment configurations, Apple enrollment profiles, terms and conditions and Company Portal branding, with their assignments.

## SharePoint access

Lists the SharePoint sites, libraries, folders and files one person can open, and how they got access. Microsoft 365 has no report or query for this: the admin center shows who can access a site, not what a person can access. So Tenant Lens reads the permissions of every library, folder and file on every site.

**Enter:** the person's UPN, email address, alias or object ID.

### Options

- **Include OneDrive** (off by default): also checks every user's OneDrive. OneDrive usually holds most of a tenant's files, so the search takes much longer.
- **Include inherited items** (on by default): also lists every folder and file the person can open because it inherits access from a library or folder above it. Turn it off in a large tenant to list only libraries and the items with permissions of their own. A library or folder in those results still includes everything inside it, unless an item has its own permissions.

### How the search works

1. **Find the person.** First as a UPN or object ID, then by primary email address, then by alias. If several users have the address, the search stops and asks for the UPN.
2. **Read their groups.** Every Entra group the person is a member of, directly or through nested groups, and every group they own. For nested membership, Tenant Lens also works out the chain of groups in between.
3. **List the sites.** Every SharePoint site in the tenant, without OneDrive unless **Include OneDrive** is checked.
4. **Check each site,** four sites at a time:
   - The site's admins, read through the SharePoint API.
   - Each document library's own permissions.
   - Every folder and file in the library, folder by folder. Permissions are read for 20 items at a time in one Graph batch request.
   - The members of every SharePoint group that has a permission, read once per site through the SharePoint API.

Results appear while the search runs, and the status line shows how many sites and items have been checked. **Stop** ends the search early and keeps the results found so far. When Graph or SharePoint is busy (throttling), requests wait and are retried up to eight times.

### Results

| Column | Meaning |
| --- | --- |
| Type | Site, Library, Folder or File |
| Site | The site's name |
| Location | The path: library, then folders, then the item |
| Access | The highest level the person has (see below) |
| Through | How the person gets that access (see below) |

Double-click a result to open it in the browser.

**Access** levels, from highest to lowest:

| Level | Meaning |
| --- | --- |
| Site admin | Can open and change everything on the site, including its permissions |
| Full control | Owner or Full Control permission |
| Edit | Edit or Contribute permission, or an edit sharing link |
| Read | Read or View Only permission, or a view sharing link |

Permissions that give only "Limited Access" (which SharePoint adds so a person can reach an item shared deeper inside) are not counted as access. A custom permission level is shown by its name.

**Through** values:

| Through | Meaning |
| --- | --- |
| Direct | The person was given access by name. |
| Entra group '…' | Through membership of the named Entra group. For nested membership, "member through" lists the groups in between, starting with the one the person is a direct member of. |
| Owner of Entra group '…' | As an owner of the named Microsoft 365 group. |
| SharePoint group '…' | Through a site's Owners, Members, Visitors or another SharePoint group, followed by how the person is in it (directly or through an Entra group). |
| Everyone except external users | Given to all members of the organization. Not counted for guests. |
| Everyone | Given to everyone with an account in the tenant, including guests. |
| Sharing link for specific people | A sharing link that names the person, or one of their groups ("Sharing link via …"). |
| Sharing link for the whole organization | Anyone in the organization who has the link can open the item. The person may not have the link. Not counted for guests. |
| Sharing link for anyone | Anyone who has the link can open the item, without signing in. The person may not have the link. |
| Inherited from '…' | The item gets this access from the named library or folder above it. Shown only with **Include inherited items**. |
| Also inherited from '…' | The item has access of its own and also inherits access from above. |

When an item gives access in several ways, each one is on its own line. For a **Site** result, the Access column shows **Site admin** and Through shows how the person is an admin: directly or through a group.

### Limits

- Only document libraries are checked, not SharePoint lists or pages.
- Access through admin roles, such as SharePoint Administrator or Global Administrator, is not listed: those roles are not item permissions.
- In a large tenant the search can take a long time, because every item's permissions must be read. Turning off **Include inherited items** makes the results shorter, not the search faster.
- If a site, library, item or SharePoint group cannot be read, the warning bar lists it (up to 100 entries) with the error, and the rest of the results are still shown. A SharePoint group whose members are hidden from others cannot be read.
- An item deleted while the search runs is skipped without a warning.

### Permissions

- **`User.Read.All`**: finds the person by UPN, email address or object ID.
- **`Group.Read.All`**: reads which groups each of the person's groups belongs to, to show nested membership.
- **`Directory.Read.All`**: lists the groups the person is a member of, directly and through nested groups. For an app, Microsoft Graph allows this only with `Directory.Read.All`.
- **Graph `Sites.Read.All`**: lists every site, its document libraries, folders and files, and the permissions on each. It also allows reading file contents, which Tenant Lens never does.
- **SharePoint `Sites.Read.All`**: reads each site's admins and the members of its SharePoint groups, which Microsoft Graph does not provide.

## SharePoint storage

Lists the largest folders across all SharePoint sites, to find what fills the tenant's storage. The SharePoint admin center shows how much each site uses, not which folders inside it.

**Choose:** the minimum size, from 10 MB to 100 GB, and the depth, then select **Search**. While it runs, the button changes to **Stop**, which keeps what was found so far.

### How the search works

1. Lists every SharePoint site. OneDrives are left out: they are personal storage, and the User checker shows each one's use.
2. Reads each document library's total size. A library smaller than the minimum is not opened.
3. Lists the folders in each library. Microsoft Graph gives each folder's size with everything inside it, so a folder smaller than the minimum is not opened either: nothing inside it can be larger. This keeps the search short even in large tenants.
4. Goes down as many levels as the depth: **1** lists the folders directly in each library, **2** also the folders inside them, **3** one level more.

### Results

At most 100 folders, the largest first. When more folders reach the minimum, the status line says how many.

| Column | Meaning |
| --- | --- |
| Location | The site, the document library and the folders above this folder |
| Size | The space the folder takes, with every file and folder inside it |
| Folder | The folder's name. Double-click a row to open the folder in the browser |

A folder and the folders inside it can both be listed, because each one's size includes everything inside it. The export adds **Size in bytes** and **URL**.

### Limits

- The size is what Microsoft Graph reports for the folder. A site's storage in the SharePoint admin center can be larger, because it also counts things that are not in any folder, such as the recycle bin.
- Libraries and folders that cannot be read are listed in a warning above the results.

### Permissions

- **Graph `Sites.Read.All`**: lists every site, its document libraries and their folders with their sizes. It also allows reading file contents, which Tenant Lens never does.

## Cleanup report

Lists users, devices and groups that may no longer be needed, so you can review them before removing them. The admin centers show this per object, or only in separate reports. This tab brings the four common checks together in one list.

Tenant Lens only lists the candidates. It never disables or deletes anything: removing them is up to you, in the admin centers.

### Options

Each option can be turned on or off. All four are on by default, and each needs only its own permissions (see the [setup guide](entra-setup.md#4-add-the-permissions)).

| Option | Listed when | Date used |
| --- | --- | --- |
| **Inactive users** | The user has not signed in for 90 days. A user who never signed in is listed once the account is more than 90 days old, so new accounts are not listed. | The latest of the last interactive, non-interactive and successful sign-in (`signInActivity`). Needs a Microsoft Entra ID P1 or P2 licence. |
| **Inactive Entra devices** | The device has not signed in to Entra ID for 90 days. A device with no sign-in is listed once it was registered more than 90 days ago. | `approximateLastSignInDateTime`. Microsoft updates it at most about once every 14 days, so it can be up to two weeks behind. |
| **Inactive Intune devices** | The device has not checked in with Intune for 90 days. A device that never checked in is listed once it was enrolled more than 90 days ago. | `lastSyncDateTime`. |
| **Empty groups** | The group has no members. Owners do not count as members. This includes Microsoft 365 groups, security groups and distribution lists. | None: groups have no activity date. |

### Results

| Column | Meaning |
| --- | --- |
| Type | User, Guest, Entra device, Intune device or Group |
| Name | The display name or device name |
| Details | For users, the UPN. For devices, the operating system and version, and how an Entra device is joined (Entra joined, Hybrid joined or Entra registered) or which user an Intune device belongs to. For groups, the group type (Microsoft 365, Security, Mail-enabled security or Distribution list), and whether its membership is dynamic. "synced from on-premises" means the object comes from Active Directory and must be removed there. |
| Last activity | The date of the last sign-in or check-in, or **Never**. **n/a** for groups, which have no activity date. |
| Created | When the account was created, the device registered or enrolled, or the group created |
| Reason | Why the object is listed: **No sign-in for 90 days** or **Never signed in** for users and Entra devices, **No check-in for 90 days** or **Never checked in** for Intune devices, and **No members** for groups |
| Status | For users and Entra devices: **Enabled**, or **Disabled** when sign-in is blocked. For Intune devices: **Primary user assigned** or **No primary user**, such as a shared or kiosk device. **n/a** for groups, and where Microsoft Graph does not say. |
| Object ID | The object's ID in Entra ID, or the device's ID in Intune, to find it in the admin center or in Graph |

The same device often appears twice, once as an Entra device and once as an Intune device, because Entra ID and Intune each keep their own record of it.

### Before you remove anything

- **Check each candidate.** Emergency access (break-glass) accounts, service accounts and shared mailboxes may rarely or never sign in, and still be needed.
- **Empty groups** may be used on purpose: as targets for Conditional Access or Intune assignments to be filled later, as distribution lists, or as dynamic groups whose rule currently matches nobody.
- **Disable before you delete.** A disabled account or device can be enabled again if it turns out to be needed. A deleted user or Microsoft 365 group can be restored for 30 days.

### Limits

- The period is 90 days.
- Dynamic distribution groups exist only in Exchange Online, not in Entra ID, so Microsoft Graph cannot list them and they are not checked.
- The tab reads every user, device and group in the tenant, so in a large tenant the search can take a few minutes.
- If an option cannot be read, for example sign-in dates without an Entra ID P1 licence, the warning bar names it with the error, and the other options are still listed.

### Permissions

Each option needs only its own permissions:

- **Inactive users:** **`User.Read.All`** lists every user, with when the account was created and whether it is enabled. **`AuditLog.Read.All`** adds each user's last sign-in date (`signInActivity`), which also needs Entra ID P1 or P2. It can read all sign-in and audit logs; Tenant Lens reads only the date.
- **Empty groups:** **`Group.Read.All`** lists every group and whether it has members.
- **Inactive Entra devices:** **`Device.Read.All`** lists every Entra device with its last sign-in date.
- **Inactive Intune devices:** **`DeviceManagementManagedDevices.Read.All`** lists every Intune device with the date it last checked in.

## User requests

Lists what users asked admins for, in one table, so nothing waits unanswered in an admin center you do not check often. Choose the kinds of request, then select **Search**. It lists the requests of the last 30 days, and pending ones of any age, with the pending ones first.

### Options

- **App consent:** users asking an admin to approve an app, through the admin consent workflow. One row for each user who asked, with the app, the permissions it wants and the user's reason.
- **Reported emails** (Exchange Online): emails users reported with the Report button in Outlook, as phishing, spam or not junk. Admin submissions are left out. The row gives the subject and sender, the category the user chose, Microsoft's verdict, and whether it was an attack simulation.
- **Access packages** (Entra ID P2): users requesting an access package, or giving one up, in entitlement management, with their justification. Requests made by admins or by the system are left out.
- **Only pending:** hides the requests an admin has already answered.

### Results

| Column | Meaning |
| --- | --- |
| Type | App consent, Reported email or Access package |
| Requested by | The user's name and address |
| Request | The app and its permissions, the reported email and its sender, or the access package |
| Requested | When the user made the request, in local time |
| Status | **Pending**, **Completed** or **Expired** for app consent; **Not reviewed** or **Reviewed:** with the admin's verdict for reported emails; **Pending approval**, **Approved**, **Denied**, **Failed** and so on for access packages |
| Details | The user's reason, or what Microsoft found in a reported email |

A request is pending while an admin still has to act on it: an app consent request in progress, a reported email no admin reviewed, or an access package request awaiting approval.

### Limits

- Tenant Lens only lists the requests. Approve, deny or review them in the Entra admin center or the Defender portal.
- App consent requests exist only when the admin consent workflow is turned on. The Tenant check reports it when it is off.
- PIM role activation requests are not listed: Microsoft allows an app to read them only with a ReadWrite permission, which goes against the read-only principle.
- Licence requests from the Microsoft 365 admin center, Teams app requests and SharePoint access requests have no API that Tenant Lens can read.

### Permissions

Each option needs only its own permission:

- **App consent:** **`ConsentRequest.Read.All`** reads requests from users to approve an app, with the permissions asked for and the user's reason.
- **Reported emails:** **`ThreatSubmission.Read.All`** reads emails users reported: subject, sender, recipient, the category they chose and Microsoft's verdict, not the message content.
- **Access packages:** **`EntitlementManagement.Read.All`** reads access package requests with the requestor's justification. It can also read every catalog, access package and assignment.

## Tenant check

Checks settings and objects across the tenant and lists each check as **Pass**, **Issue** or **n/a**. Select **Run**; the status line shows how many checks have finished.

- **Pass:** the setting or objects look right. Details says what was checked.
- **Issue:** something needs attention. Details names what was found, with up to five examples.
- **n/a:** the feature is not used (for example no Apple devices), or the check cannot run. Details says why: **Missing permission:** names the permission to add to the app registration, **Not licensed:** means the tenant lacks the licence (turn the product off in Settings), and **Not set up in this tenant** names a one-time setup step. Hover over a result to see the permission the check needs.

Each check needs only its own permissions, so add only those for the checks you want (see the [setup guide](entra-setup.md#4-add-the-permissions)). The tenant check only reads; it never changes anything.

### Checks

| Area | Check | Issue when |
| --- | --- | --- |
| Connectors and expiring items | App secrets and certificates | A secret or certificate of an app registration expires within 60 days, or has expired |
| | SAML signing certificates | The signing certificate of a SAML app expires within 60 days |
| | Apple push certificate (APNs), enrollment tokens (ADE), VPP tokens | One expires within 60 days, or a VPP token is not valid |
| | Entra Connect / Cloud Sync: last sync | The last directory sync was more than 3 hours ago |
| | Entra Connect / Cloud Sync: object errors | Synced users have provisioning errors, such as duplicate attributes |
| | Password hash sync | Directory sync is used, but password hash sync is off |
| | Intune certificate connectors, Intune connector for Active Directory | A connector is not active, or was not seen for 2 days |
| | Managed Google Play | It is connected, but the last app sync failed |
| | Mobile Threat Defense connectors, device management partners | A connector or partner is unresponsive, rejected or terminated |
| | Custom domains verified | A domain is not verified |
| Identity | Global Administrators | Fewer than 2 or more than 4 are active. Members of a group that holds the role are counted one by one. PIM-eligible ones are counted separately |
| | Permanent privileged role assignments | More than 2 permanent assignments of privileged roles (needs PIM, so Entra ID P2) |
| | Users without MFA, admins without MFA | A member user or an admin has not registered an MFA method |
| | Users with only SMS or voice MFA | A user's only methods are text messages or phone calls |
| | MFA required for all users | Neither security defaults nor an enabled Conditional Access policy requires MFA for all users and all apps, or the policies exclude more than the emergency access accounts. Details lists who is excluded from every such policy: users, groups, roles, guests and apps. Someone excluded from one policy but covered by another is not counted. Up to two excluded users pass, as the emergency access accounts |
| | Legacy authentication blocked | Neither security defaults nor an enabled policy blocks Exchange ActiveSync and other legacy clients for all users, or the policies exclude more than the emergency access accounts, by the same rules as the MFA check |
| | Conditional Access policies in report-only mode | A policy only reports, and is not enforced |
| | Risky users, risky service principals | One is at risk and was not remediated or dismissed (Entra ID P2, Workload ID Premium) |
| | Stale users, guests and devices | One had no activity for 90 days, by the same rules as the Cleanup report |
| | Disabled accounts with licences | A disabled account still holds a licence |
| | Disabled accounts with admin roles, admin accounts synced from on-premises | An admin role is held by a disabled account, or by an account synced from Active Directory, directly or as a member of a group that holds the role |
| | Admin roles given to groups | A group holding a privileged role has owners, who can add members and so give the role to anyone. Details lists each such group with its roles and members |
| | Phishing-resistant MFA for admins | No enabled policy requires a phishing-resistant authentication strength (passkeys and security keys, Windows Hello, certificates) for all apps, or a privileged role is not covered. Exclusions are listed as in the MFA check (Entra ID P1) |
| | Device code sign-in blocked | No enabled policy blocks the device code flow for all users. Phishing campaigns use it to get tokens without a password (Entra ID P1) |
| | User risk policy, sign-in risk policy | No enabled policy acts on high user risk or high sign-in risk for all users, by requiring a password change, MFA or remediation, or by blocking (Entra ID P2) |
| | App registration by users | Any user can register apps |
| | Tenant creation by users | Any user can create new Entra ID tenants |
| | Guest user access | Guests have the same access to the directory as members |
| | Cross-tenant access defaults | By default, MFA or device claims from every other tenant are trusted, or users of every other tenant can reach Teams shared channels (B2B direct connect). Partner tenants with their own settings are counted |
| | Guest invitations | Anyone, including guests, can invite guests |
| | Microsoft 365 groups without owners | A Microsoft 365 group has no owner |
| | Dynamic group processing | A dynamic group's rule processing is paused or failing |
| | Group licensing errors | A group could not assign its licences to some members |
| Applications and consent | Apps with high-privilege permissions | An app holds a Microsoft Graph, Exchange Online or SharePoint permission that can read or send all mail (including `Mail.Read` and Exchange's `full_access_as_app`), change the directory or all files, or grant more rights: as an application permission, or as delegated consent for everyone. Exchange can limit mail permissions to some mailboxes (RBAC for Applications); Tenant Lens cannot read that, so check it for each app listed |
| | User consent to apps | Users can consent to any app for any permission, or a custom consent policy is assigned, which Tenant Lens cannot evaluate. Microsoft's low-risk and recommended policies pass |
| | Admin consent workflow | Users cannot ask an admin to approve an app |
| | App registrations without owners | An app registration has no owner |
| | Apps from unverified publishers | An app from another organization (not Microsoft) has no verified publisher |
| | App credentials added in the last 30 days | A secret or certificate was added to an app. Attackers do this to keep access, so check each was expected |
| Intune and devices | Noncompliant devices | A device is noncompliant, in conflict or in error. Details also counts devices in grace period and not evaluated |
| | Devices without a compliance policy | The tenant marks devices without a compliance policy as compliant |
| | Devices not checked in for 30 days | A device did not check in with Intune for 30 days |
| | BitLocker encryption, recovery keys stored in Entra ID | A Windows device is not encrypted, or is encrypted without its recovery key in Entra ID. Only key IDs are read, never the keys |
| | Windows LAPS coverage | Windows LAPS is in use, but a Windows device has not backed up its password. Only device IDs are read, never the passwords |
| | Windows 10 devices | A device still runs Windows 10, whose support ended in October 2025 |
| | Duplicate devices | A serial number appears on more than one device |
| | Autopilot failures in the last 30 days | An Autopilot deployment failed |
| | Unassigned policies and profiles | A compliance policy or configuration profile is assigned to nobody |
| Defender and security | Open incidents | A high or medium incident is open, or an open incident is unassigned. Details gives the counts and the age of the oldest |
| | Windows devices not onboarded to Defender | A Windows device in Intune is not in Defender for Endpoint |
| | Defender sensors with problems | A sensor has impaired communication or sends no data. Inactive devices are counted in Details |
| | Exploited critical vulnerabilities | A critical vulnerability with a known exploit is on your devices (Defender Vulnerability Management) |
| | Defender for Identity sensors | A sensor is not healthy |
| | Microsoft Secure Score | The score is below 50%. Details shows the change over the last 30 days |
| Email DNS records | SPF records | A domain has no SPF record, more than one, or one that allows every server (+all) |
| | DMARC records | A domain has no DMARC record, or its policy is not quarantine or reject |
| | DKIM records for Exchange Online | A mail domain is missing its selector1 or selector2 CNAME record |
| SharePoint and OneDrive | Tenant sharing level | "Anyone" links, which work without signing in, are allowed |
| Licensing and service | Unassigned licences | A paid product has unassigned licences |
| | Subscriptions expiring or suspended | A subscription is in warning, suspended or locked out, or a trial ends within 30 days |
| | Service health incidents | A Microsoft 365 service has an open incident |
| | Message center actions due | A Message center post asks for action within 60 days |
| | Security and technical contacts | The organization profile has no technical or security contact |
| Recommendations | Secure Score improvement actions | An improvement action is not done. Actions marked in the Defender portal as risk accepted or handled by a third party are left out |
| | Entra ID recommendations | Entra ID lists an active recommendation. Completed, dismissed and postponed ones are left out |
| | Defender for Endpoint security recommendations | Defender lists an active recommendation for at least one onboarded device |

The Recommendations area gathers what Microsoft's own panels suggest fixing. Each check has a summary row, and below it one row per open recommendation, named after its source:

- **Secure Score:** the service, the points it has and could have, the user impact and effort, and a link to the action in the Defender portal. Most points first.
- **Entra:** the priority, Microsoft's description of what was found (such as how many users are affected) and a link to the first step. High priority first.
- **Defender for Endpoint:** how many devices are exposed, their vulnerabilities, whether an exploit is public or an alert is active, and how it is fixed. Only the 25 with the most impact are listed; the summary row gives the total.

The status line counts these rows apart from the checks.

The email DNS checks look up the tenant's own verified domains (not the onmicrosoft.com ones) through the PC's DNS resolver, like any other program. Unused domains are checked too: they also need SPF and DMARC records, so they cannot be used to spoof mail.

### Not checked yet

Exchange Online, Security & Compliance and Teams settings are not checked. For app-only use, Microsoft offers them only through PowerShell modules, whose underlying APIs are undocumented POST calls, which the read-only principle excludes. They include transport and inbox rules, forwarding, anti-spam and Safe Links policies, mailbox delegation, SMTP AUTH, the audit log setting, DLP, retention and Teams external access.

Checks that need someone's judgement are not automated, such as whether the emergency access accounts are tested, or whether a backup restore was tested.

### Permissions

Each check needs only its own permissions; a check whose permission is missing shows **n/a** and names it.

- **`Application.Read.All`**: app secrets and certificates, SAML signing certificates, high-privilege apps, apps without owners, unverified publishers, app credentials added recently.
- **`DelegatedPermissionGrant.Read.All`**: high-privilege apps with delegated consent.
- **`Policy.Read.All`**: Conditional Access checks (MFA, legacy authentication, phishing-resistant MFA for admins, device code, risk policies, report-only policies), guest invitations and access, app registration and tenant creation by users, cross-tenant access defaults, user consent and the admin consent workflow.
- **`RoleManagement.Read.Directory`**: Global Administrators, permanent privileged roles, disabled and synced admins, and admin roles given to groups.
- **`AuditLog.Read.All`**: MFA registration, stale users and app credentials added recently. It can read all sign-in and audit logs.
- **`User.Read.All`**, **`Group.Read.All`**, **`Device.Read.All`**: sync errors, disabled accounts, stale users and devices, group owners, dynamic groups and group licensing errors.
- **`Organization.Read.All`**, **`OnPremDirectorySynchronization.Read.All`**, **`Domain.Read.All`**: directory sync, password hash sync, domains, email DNS records and technical contacts.
- **`IdentityRiskyUser.Read.All`**, **`IdentityRiskyServicePrincipal.Read.All`**: risky users and service principals.
- **`DeviceManagementServiceConfig.Read.All`**, **`DeviceManagementApps.Read.All`**, **`DeviceManagementConfiguration.Read.All`**: Apple tokens, Intune connectors and partners, compliance settings and unassigned policies.
- **`DeviceManagementManagedDevices.Read.All`**: compliance, check-in, BitLocker, Windows 10, duplicate devices, Autopilot and Defender onboarding.
- **`BitlockerKey.ReadBasic.All`**: whether recovery keys are stored in Entra ID. It reads only key IDs, never the keys.
- **`DeviceLocalCredential.ReadBasic.All`**: Windows LAPS coverage. It reads only device IDs, never the passwords.
- **`SecurityIncident.Read.All`**, **`SecurityEvents.Read.All`**, **`SecurityIdentitiesSensors.Read.All`**: open incidents, Secure Score and its improvement actions, and Defender for Identity sensors.
- **`DirectoryRecommendations.Read.All`**: Entra ID recommendations.
- **`SharePointTenantSettings.Read.All`**: the tenant sharing level.
- **`LicenseAssignment.Read.All`**, **`ServiceHealth.Read.All`**, **`ServiceMessage.Read.All`**: licences and subscriptions, service health and Message center.
- **WindowsDefenderATP `Machine.Read.All`**, **`Vulnerability.Read.All`**, **`SecurityRecommendation.Read.All`**: device onboarding and sensors, exploited vulnerabilities, and Defender security recommendations.

## User checker

Looks for problems around one person: their account, sign-ins, mailbox and OneDrive, and each device Intune lists for them. Enter the person's UPN, email address or object ID and select **Check**. Each check is listed as **Pass**, **Issue** or **n/a**, as on the Tenant check tab. The **Source** column shows whether it is about the account or a device.

| Source | Check | Issue when |
| --- | --- | --- |
| Account | Sign-in allowed | Sign-in is blocked |
| | Licence assignment | A licence could not be assigned, with the reason, such as no licences left |
| | Directory sync | The user has Active Directory sync errors, such as a duplicate UPN |
| | MFA registration | No MFA method is registered, or only SMS or voice calls |
| | User risk | The user is at risk in Identity Protection (Entra ID P2) |
| | Failed sign-ins (last 7 days) | A sign-in failed. Details groups them by error code and reason. Prompts that are a normal step of a successful sign-in, such as the MFA prompt, are not counted |
| | Blocked by Conditional Access (last 7 days) | A sign-in was blocked, with the policies that blocked it |
| | Risky sign-ins (last 7 days) | A sign-in had medium or high risk, with its IP address and country |
| | Failed directory changes (last 30 days) | A change to the user failed, such as a password reset |
| | Failed or blocked mail (last 7 days) | Mail sent or received by the user failed, was quarantined, or was filtered as spam (message trace) |
| | Open security incidents involving the user | An open Defender XDR incident has alerts about the user: their account, their mailbox or mail sent to them. This includes Defender for Office 365 (for example phishing, or a user restricted from sending), Defender for Identity, Entra ID Protection and Purview DLP alerts |
| | eDiscovery holds | The mailbox is in an active Purview eDiscovery hold, so its content cannot be permanently deleted. Not an error, but shown so it is not missed |
| | Admin roles | The user holds a privileged role, directly, through a group (also nested) or as eligible in PIM, so a compromise of the account reaches much of the tenant. Other roles are listed with a Pass |
| | Password and sign-in method changes (last 30 days) | The password was changed or reset, or an MFA method was added, changed or removed. Details says when and by whom; attackers often add their own MFA method |
| | Suspicious inbox rules | An enabled inbox rule forwards or redirects mail outside the organization, deletes mail, or marks it as read, which hides it. Forwarding inside the organization is listed without an issue. Reads the rules, not the mail (Exchange Online) |
| | Apps the user consented to | The user consented to an app that can reach their mail, files, chats, contacts or calendar, or change data. Unverified publishers are marked. Such access survives a password reset |
| | Sign-ins from new countries (last 7 days) | A successful sign-in came from a country not seen in the 23 days before. Catches sign-ins Microsoft did not mark as risky (Entra ID P1) |
| | OneDrive storage | The user's OneDrive uses 90% or more of its storage limit; a full OneDrive no longer accepts or syncs files. n/a when the user has no OneDrive yet (SharePoint and OneDrive) |
| Each Intune device | Compliance | The device is not compliant, with the failing policies and settings |
| | Configuration profiles | A profile has an error or conflict on the device |
| | App installs | An app failed to install on the device |
| | Check-in and encryption | The device did not check in for 7 days, or a Windows or macOS disk is not encrypted |
| | Defender antivirus (Windows) | Real-time protection is off, signatures are out of date, a scan is overdue, a restart is needed, or malware was found and not removed |
| | Defender for Endpoint (Windows) | The device is not onboarded, is isolated from the network, has app execution restricted, has a sensor problem, a medium or high risk score, a high exposure level, or was not seen for 7 days |
| | Critical vulnerabilities (Windows) | A critical vulnerability with a known exploit is on the device |
| | Defender alerts (Windows) | The device has open alerts in Defender for Endpoint |
| | Failed sign-ins from this device (last 7 days) | A sign-in of the user from this device failed |

Sign-in logs need a Microsoft Entra ID P1 licence; without it, those checks show n/a. Check **Only issues** to hide the checks that passed or are n/a; the Tenant check tab has the same option.

### Not checked

- **Event logs and diagnostic logs on the devices.** Reading them needs either Intune's "Collect diagnostics", which is a device action, or a Defender advanced hunting query, which is sent as a POST request. Both are outside Tenant Lens's read-only rule. The checks above use what Intune and Defender already report about each device.
- **Devices that are only registered in Entra ID** and not managed by Intune.
- **Litigation hold, retention holds and a block on sending set in Exchange.** They are only available through Exchange Online PowerShell. A user restricted from sending because of spam is reported through the incidents check, as Defender raises an alert for it.

### Permissions

Each check needs only its own permissions; a check whose permission is missing shows **n/a** and names it.

- **`User.Read.All`**: the account, sign-in allowed, licences and directory sync.
- **`Group.Read.All`**, **`RoleManagement.Read.Directory`**: admin roles, also through groups.
- **`AuditLog.Read.All`**: MFA registration, failed and blocked sign-ins, risky sign-ins, sign-ins from new countries and failed sign-ins from each device (Entra ID P1), failed directory changes, and password and MFA changes.
- **`DelegatedPermissionGrant.Read.All`**, **`Application.Read.All`**: apps the user consented to.
- **`Domain.Read.All`**: which inbox rules forward outside the organization.
- **`IdentityRiskyUser.Read.All`**: the user's risk level (Entra ID P2).
- **`DeviceManagementManagedDevices.Read.All`**, **`DeviceManagementConfiguration.Read.All`**, **`DeviceManagementApps.Read.All`**: the user's Intune devices, their compliance, profiles, app installs, encryption and Defender antivirus state.
- **`ExchangeMessageTrace.Read.All`**: failed or blocked mail, from the message trace: senders, recipients, subjects and delivery status, not message content. It needs a one-time setup step in the tenant (see the [setup guide](entra-setup.md#4-add-the-permissions)).
- **`Sites.Read.All`**: OneDrive storage used and its limit. It also allows reading the files in every site and OneDrive, which Tenant Lens never does.
- **`MailboxSettings.Read`**: suspicious inbox rules. It reads every user's inbox rules and mailbox settings, such as automatic replies, but not their mail.
- **`SecurityIncident.Read.All`**, **`SecurityAlert.Read.All`**: open incidents involving the user, found through the alerts in each incident.
- **`eDiscovery.Read.All`**: eDiscovery holds. It can also read the cases, searches and results in Purview eDiscovery.
- **WindowsDefenderATP `Machine.Read.All`**, **`Vulnerability.Read.All`**, **`Alert.Read.All`**: the user's devices in Defender for Endpoint, their exploited vulnerabilities and open alerts.
