# Features

What each tab of Tenant Lens does, what it reads from the tenant, and what its results mean.

Every tab only reads. Tenant Lens sends nothing but GET requests to Microsoft Graph and SharePoint, and never changes anything in the tenant. The permissions each tab needs are listed in the [setup guide](entra-setup.md#4-add-the-permissions).

## Before you search

- Select **Connect** at the top right first. If you start a search while disconnected, Tenant Lens connects first and then runs it.
- Spaces, line breaks and invisible characters copied along with a value (such as zero-width spaces) are removed before the search, and the field shows the cleaned value.
- Values that cannot be a valid address, name or ID are rejected before anything is sent to the tenant.
- Press **Enter** in a search box to search.

## Working with results

These work the same way on every tab:

- **Sort:** click a column name to sort by it, A to Z. Click it again to sort Z to A. Results that arrive while a search is still running go straight to their sorted place.
- **Resize:** drag the line between two column names to change a column's width.
- **Export to Excel:** saves the results, in the order shown, to an `.xlsx` file named `Tenant Lens - <tab> - <date and time>`. The export has one extra column the table does not show: **Object ID** on Email search, **Group name** on Intune assignments and **URL** on SharePoint access. Every cell is saved as text, so nothing in the results can run as a formula when the file is opened.

> [!WARNING]
> Exported files can contain sensitive tenant data: names and email addresses, group memberships, Intune configuration, and the locations of files and who can open them. Tenant Lens keeps data on your PC, but an exported file is no longer under its control. Save exports only where other people cannot read them, share them only with people allowed to see that data, and delete them when no longer needed.
- **Status line:** under the results, it shows how many results were found, or why the search failed.
- **Warnings:** on Intune assignments and SharePoint access, when part of the tenant could not be read, a warning bar above the results says which part and why. The remaining results are still shown, but may be incomplete. Email search has no partial results: if a query fails, the status line shows the error.

## Email search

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

The full list is `Areas` in [`Services/IntuneAssignmentService.cs`](../Services/IntuneAssignmentService.cs).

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
