using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// Applications and consent.
public sealed partial class HealthCheckService
{
    private const string AreaApplications = "Applications and consent";
    private const string GraphAppId = "00000003-0000-0000-c000-000000000000";

    /// <summary>Tenants that publish Microsoft's own apps; their apps are not "unverified".</summary>
    private static readonly HashSet<string> MicrosoftTenants = new(StringComparer.OrdinalIgnoreCase)
    {
        "f8cdef31-a31e-4b4a-93e4-5f571e91255a",
        "72f988bf-86f1-41af-91ab-2d7cd011db47",
    };

    private IEnumerable<Check> ApplicationChecks()
    {
        yield return new Check(AreaApplications, "Apps with high-privilege permissions", "Application.Read.All, DelegatedPermissionGrant.Read.All", HighPrivilegeAppsAsync);
        yield return new Check(AreaApplications, "User consent to apps", "Policy.Read.All", UserConsentAsync);
        yield return new Check(AreaApplications, "Admin consent workflow", "Policy.Read.All", AdminConsentWorkflowAsync);
        yield return new Check(AreaApplications, "App registrations without owners", "Application.Read.All", OwnerlessAppsAsync);
        yield return new Check(AreaApplications, "Apps from unverified publishers", "Application.Read.All, Organization.Read.All", UnverifiedAppsAsync);
        yield return new Check(AreaApplications, "App credentials added in the last 30 days", "AuditLog.Read.All", RecentCredentialsAsync);
    }

    /// <summary>Permissions that can read all mail, change the directory or grant more permissions.</summary>
    [GeneratedRegex(@"ReadWrite\.All$|^Mail\.(ReadWrite|Send)|^RoleManagement\.ReadWrite|^AppRoleAssignment\.ReadWrite|^Application\.ReadWrite|^Directory\.ReadWrite|FullControl|^full_access_as_app$", RegexOptions.IgnoreCase)]
    private static partial Regex HighPrivilege();

    private async Task<HealthOutcome> HighPrivilegeAppsAsync()
    {
        var graph = (await List(Graph + $"servicePrincipals?$filter=appId eq '{GraphAppId}'&$select=id,appRoles")).First();
        var graphId = Text(graph, "id")!;
        var roles = Array(graph, "appRoles").ToDictionary(r => Text(r, "id") ?? string.Empty, r => Text(r, "value") ?? string.Empty, StringComparer.OrdinalIgnoreCase);

        var found = new List<string>();
        foreach (var assignment in await List(Graph + $"servicePrincipals/{graphId}/appRoleAssignedTo?$top=999"))
        {
            if (roles.TryGetValue(Text(assignment, "appRoleId") ?? string.Empty, out var permission) && HighPrivilege().IsMatch(permission))
            {
                found.Add($"{Text(assignment, "principalDisplayName")} ({permission})");
            }
        }

        // Delegated permissions consented for the whole organization.
        foreach (var grant in await List(Graph + $"oauth2PermissionGrants?$filter=resourceId eq '{graphId}' and consentType eq 'AllPrincipals'"))
        {
            var risky = (Text(grant, "scope") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(s => HighPrivilege().IsMatch(s)).ToList();
            if (risky.Count > 0)
            {
                var client = await Item(Graph + $"servicePrincipals/{Uri.EscapeDataString(Text(grant, "clientId") ?? string.Empty)}?$select=displayName");
                found.Add($"{Text(client, "displayName")} ({string.Join(", ", risky)}, delegated)");
            }
        }

        return found.Count == 0
            ? HealthOutcome.Pass("No app holds Microsoft Graph permissions to change the directory, read all mail or grant itself more rights.")
            : HealthOutcome.Issue($"Review these, and remove permissions the apps do not need: {Names(found)}.");
    }

    private async Task<HealthOutcome> UserConsentAsync()
    {
        var policy = await AuthorizationPolicyAsync();
        var assigned = Child(policy, "defaultUserRolePermissions") is { } permissions
            ? Strings(permissions, "permissionGrantPoliciesAssigned")
            : new List<string>();
        return assigned.Any(p => p.EndsWith("microsoft-user-default-legacy", StringComparison.OrdinalIgnoreCase))
            ? HealthOutcome.Issue("Users can consent to any app asking for any permission they hold. Allow only low-risk permissions from verified publishers, or none.")
            : assigned.Any(p => p.EndsWith("microsoft-user-default-low", StringComparison.OrdinalIgnoreCase))
                ? HealthOutcome.Pass("Users can consent only to low-risk permissions from verified publishers.")
                : HealthOutcome.Pass("Users cannot consent to apps; an admin must approve them.");
    }

    private async Task<HealthOutcome> AdminConsentWorkflowAsync()
    {
        var policy = await Item(Graph + "policies/adminConsentRequestPolicy");
        return Flag(policy, "isEnabled")
            ? HealthOutcome.Pass("Users can ask an admin to approve an app.")
            : HealthOutcome.Issue("The admin consent workflow is off, so users who need an app cannot ask for approval in Entra ID.");
    }

    private async Task<HealthOutcome> OwnerlessAppsAsync()
    {
        var apps = await List(Graph + "applications?$select=displayName&$expand=owners($select=id)");
        var ownerless = apps.Where(a => Array(a, "owners").Count == 0).Select(a => Text(a, "displayName") ?? "?").ToList();
        return ownerless.Count == 0
            ? HealthOutcome.Pass($"All {Count(apps.Count, "app registration")} have an owner.")
            : HealthOutcome.Issue($"{Count(ownerless.Count, "app registration")} without an owner, so nobody is responsible for their secrets and permissions: {Names(ownerless)}.");
    }

    private async Task<HealthOutcome> UnverifiedAppsAsync()
    {
        var tenantId = Text((await List(OrganizationUrl)).First(), "id");
        var apps = await List(Graph + "servicePrincipals?$filter=servicePrincipalType eq 'Application'&$select=displayName,appOwnerOrganizationId,verifiedPublisher&$top=999");
        var unverified = apps.Where(a => Text(a, "appOwnerOrganizationId") is { } owner && !Same(owner, tenantId) && !MicrosoftTenants.Contains(owner)
                && (Child(a, "verifiedPublisher") is not { } publisher || Text(publisher, "verifiedPublisherId") is null))
            .Select(a => Text(a, "displayName") ?? "?").ToList();
        return unverified.Count == 0
            ? HealthOutcome.Pass("Every app from another organization has a verified publisher.")
            : HealthOutcome.Issue($"{Count(unverified.Count, "app")} from other organizations without a verified publisher: {Names(unverified)}.");
    }

    private async Task<HealthOutcome> RecentCredentialsAsync()
    {
        var since = _now.AddDays(-30).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        var events = await List(Graph + $"auditLogs/directoryAudits?$filter=category eq 'ApplicationManagement' and activityDateTime ge {since}");
        var changes = events.Where(e => (Text(e, "activityDisplayName") ?? string.Empty) is var activity
                && (activity.Contains("Certificates and secrets", StringComparison.OrdinalIgnoreCase)
                    || activity.Contains("service principal credentials", StringComparison.OrdinalIgnoreCase)))
            .Select(e => Array(e, "targetResources").Select(t => Text(t, "displayName")).FirstOrDefault(n => n is not null) ?? "?")
            .ToList();
        return changes.Count == 0
            ? HealthOutcome.Pass("No secret or certificate was added to an app in the last 30 days.")
            : HealthOutcome.Issue($"{Count(changes.Count, "credential change")} in the last 30 days. Check each was expected, since attackers add credentials to existing apps to keep access: {Names(changes)}.");
    }
}
