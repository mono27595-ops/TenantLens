using System;
using System.Collections.Generic;
using System.Linq;

namespace TenantLens.Services;

/// <summary>A Microsoft product Tenant Lens can read, and what choosing it turns on.</summary>
public sealed record Product(string Name, string Description);

/// <summary>One permission the app registration needs, on which API, and why.</summary>
public sealed record Permission(string Api, string Name, string Reason);

/// <summary>
/// The products the tenant uses decide which tabs, options and checks Tenant Lens shows, and which permissions the
/// app registration needs. Checks for products the tenant does not use are hidden and never run.
/// </summary>
public static class Products
{
    public const string EntraP1 = "Entra ID P1";
    public const string EntraP2 = "Entra ID P2";
    public const string WorkloadId = "Entra Workload ID Premium";
    public const string EntraConnect = "Entra Connect / Cloud Sync";
    public const string Intune = "Microsoft Intune";
    public const string SharePoint = "SharePoint and OneDrive";
    public const string Exchange = "Exchange Online";
    public const string DefenderEndpoint = "Defender for Endpoint";
    public const string DefenderXdr = "Defender XDR incidents";
    public const string DefenderIdentity = "Defender for Identity";
    public const string Purview = "Purview eDiscovery";

    private const string Graph = "Microsoft Graph";
    private const string SharePointApi = "SharePoint";
    private const string DefenderApi = "WindowsDefenderATP";

    public static IReadOnlyList<Product> All { get; } = new[]
    {
        new Product(EntraP1, "Sign-in data: inactive users, MFA registration, failed and blocked sign-ins, dynamic groups."),
        new Product(EntraP2, "Risky users and sign-ins (Identity Protection), Privileged Identity Management, and access package requests."),
        new Product(WorkloadId, "Risky service principals."),
        new Product(EntraConnect, "Directory sync from Active Directory: last sync, sync errors, password hash sync."),
        new Product(Intune, "The Intune assignments tab, and device, compliance, BitLocker, LAPS and Apple checks."),
        new Product(SharePoint, "The SharePoint access and SharePoint storage tabs, the sharing level check, and the OneDrive storage of a user."),
        new Product(Exchange, "Mail flow of a user (message trace), emails users reported, and SPF, DKIM and DMARC records."),
        new Product(DefenderEndpoint, "Device onboarding, isolation, sensors, vulnerabilities and alerts."),
        new Product(DefenderXdr, "Open security incidents, also those involving a user."),
        new Product(DefenderIdentity, "Defender for Identity sensor health."),
        new Product(Purview, "eDiscovery holds on a user's mailbox."),
    };

    /// <summary>Products that come with others: Entra ID P2 includes everything in P1.</summary>
    public static IReadOnlyDictionary<string, string[]> Includes { get; } = new Dictionary<string, string[]>
    {
        [EntraP2] = new[] { EntraP1 },
    };

    /// <summary>
    /// Only the known product names, plus the products they include, so a damaged or old settings file cannot turn on
    /// anything unexpected, and P2 always brings P1.
    /// </summary>
    public static List<string> Known(IEnumerable<string>? names)
    {
        var known = (names ?? Enumerable.Empty<string>()).Where(n => All.Any(p => p.Name == n)).ToList();
        known.AddRange(known.Where(Includes.ContainsKey).SelectMany(n => Includes[n]).ToList());
        return All.Select(p => p.Name).Where(known.Contains).ToList();
    }

    /// <summary>The products that include this one, such as Entra ID P2 for P1.</summary>
    public static IEnumerable<string> IncludedBy(string product) =>
        Includes.Where(i => i.Value.Contains(product)).Select(i => i.Key);

    /// <summary>True when every product in the list is used; an empty list means the check needs only Entra ID.</summary>
    public static bool Covers(IReadOnlyCollection<string> used, IEnumerable<string> required) => required.All(used.Contains);

    /// <summary>The least-privileged permissions for the products, in a stable order, without repeats.</summary>
    public static IReadOnlyList<Permission> PermissionsFor(IReadOnlyCollection<string> used)
    {
        var list = new List<Permission>();
        void Add(string api, string name, string reason) => list.Add(new Permission(api, name, reason));

        // The SharePoint access tab must read a person's nested group memberships, which Microsoft allows an app
        // only with Directory.Read.All. That one permission also covers the narrower directory permissions.
        if (used.Contains(SharePoint))
        {
            Add(Graph, "Directory.Read.All", "Users, groups, devices, apps, licences and domains; group memberships for SharePoint access.");
        }
        else
        {
            Add(Graph, "User.Read.All", "Users: Email hunt, Cleanup report, Tenant check, User checker.");
            Add(Graph, "Group.Read.All", "Groups: Email hunt, Intune assignments, Cleanup report, Tenant check, User checker.");
            Add(Graph, "Device.Read.All", "Entra devices: Cleanup report, Tenant check.");
            Add(Graph, "Application.Read.All", "App registrations and enterprise apps: Tenant check, User checker.");
            Add(Graph, "DelegatedPermissionGrant.Read.All", "Consent given to apps: Tenant check, User checker.");
            Add(Graph, "Organization.Read.All", "Organization profile and contacts: Tenant check.");
            Add(Graph, "Domain.Read.All", "Domains and their email records: Tenant check, User checker.");
            Add(Graph, "LicenseAssignment.Read.All", "Licences and subscriptions: Tenant check.");
        }

        Add(Graph, "AuditLog.Read.All", "Audit logs, and with Entra ID P1 sign-in logs and MFA registration. It can read all sign-in and audit logs.");
        Add(Graph, "Policy.Read.All", "Conditional Access, security defaults, guest and consent settings: Tenant check.");
        Add(Graph, "RoleManagement.Read.Directory", "Admin roles and PIM: Tenant check, User checker.");
        Add(Graph, "SecurityEvents.Read.All", "Secure Score and its improvement actions: Tenant check.");
        Add(Graph, "DirectoryRecommendations.Read.All", "Entra ID recommendations: Tenant check.");
        Add(Graph, "ConsentRequest.Read.All", "Requests from users to approve an app: User requests.");
        Add(Graph, "ServiceHealth.Read.All", "Service incidents: Tenant check.");
        Add(Graph, "ServiceMessage.Read.All", "Message center: Tenant check.");

        if (used.Contains(EntraP2))
        {
            Add(Graph, "IdentityRiskyUser.Read.All", "Risky users: Tenant check, User checker.");
            Add(Graph, "EntitlementManagement.Read.All", "Access package requests: User requests.");
        }
        if (used.Contains(WorkloadId))
        {
            Add(Graph, "IdentityRiskyServicePrincipal.Read.All", "Risky service principals: Tenant check.");
        }
        if (used.Contains(EntraConnect))
        {
            Add(Graph, "OnPremDirectorySynchronization.Read.All", "Password hash sync: Tenant check.");
        }
        if (used.Contains(Intune))
        {
            Add(Graph, "DeviceManagementApps.Read.All", "Intune apps and app install status.");
            Add(Graph, "DeviceManagementConfiguration.Read.All", "Intune policies, profiles and their status on devices.");
            Add(Graph, "DeviceManagementScripts.Read.All", "Intune scripts and remediations: Intune assignments.");
            Add(Graph, "DeviceManagementServiceConfig.Read.All", "Apple tokens, enrollment, Autopilot and connectors.");
            Add(Graph, "DeviceManagementManagedDevices.Read.All", "Intune devices and their Defender antivirus state.");
            Add(Graph, "BitlockerKey.ReadBasic.All", "Whether BitLocker keys are stored: key IDs only, never the keys.");
            Add(Graph, "DeviceLocalCredential.ReadBasic.All", "Windows LAPS coverage: device IDs only, never the passwords.");
        }
        if (used.Contains(SharePoint))
        {
            Add(Graph, "Sites.Read.All", "Sites, libraries, folders, files and their permissions: SharePoint access. Folder sizes: SharePoint storage. OneDrive storage: User checker.");
            Add(Graph, "SharePointTenantSettings.Read.All", "Tenant sharing level: Tenant check.");
            Add(SharePointApi, "Sites.Read.All", "Site admins and SharePoint group members: SharePoint access.");
        }
        if (used.Contains(Exchange))
        {
            Add(Graph, "ExchangeMessageTrace.Read.All", "Message trace of a user: User checker. Needs a one-time setup step in the tenant.");
            Add(Graph, "MailboxSettings.Read", "Inbox rules of a user: User checker. Reads rules and settings, not mail.");
            Add(Graph, "ThreatSubmission.Read.All", "Emails users reported as phishing or junk: User requests.");
        }
        if (used.Contains(DefenderXdr))
        {
            Add(Graph, "SecurityIncident.Read.All", "Open incidents: Tenant check, User checker.");
            Add(Graph, "SecurityAlert.Read.All", "The alerts inside incidents, to find a user: User checker.");
        }
        if (used.Contains(DefenderIdentity))
        {
            Add(Graph, "SecurityIdentitiesSensors.Read.All", "Defender for Identity sensors: Tenant check.");
        }
        if (used.Contains(Purview))
        {
            Add(Graph, "eDiscovery.Read.All", "eDiscovery holds: User checker.");
        }
        if (used.Contains(DefenderEndpoint))
        {
            Add(DefenderApi, "Machine.Read.All", "Devices in Defender, isolation and sensors.");
            Add(DefenderApi, "Vulnerability.Read.All", "Vulnerabilities on devices.");
            Add(DefenderApi, "Alert.Read.All", "Open alerts on a device: User checker.");
            Add(DefenderApi, "SecurityRecommendation.Read.All", "Security recommendations: Tenant check.");
        }

        return list;
    }

    /// <summary>The permissions as text to paste, grouped by API.</summary>
    public static string PermissionsText(IReadOnlyCollection<string> used) =>
        string.Join(Environment.NewLine + Environment.NewLine, PermissionsFor(used).GroupBy(p => p.Api)
            .Select(g => g.Key + Environment.NewLine + string.Join(Environment.NewLine, g.Select(p => $"  {p.Name} - {p.Reason}"))));
}
