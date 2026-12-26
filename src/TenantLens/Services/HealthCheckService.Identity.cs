using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// Identity (Entra ID).
public sealed partial class HealthCheckService
{
    private const string AreaIdentity = "Identity";
    private static readonly HashSet<string> PhoneMethods = new(StringComparer.OrdinalIgnoreCase) { "mobilePhone", "alternateMobilePhone", "officePhone" };

    private Lazy<Task<CleanupResult>>? _stale;

    private IEnumerable<Check> IdentityChecks()
    {
        yield return new Check(AreaIdentity, "Global Administrators", "RoleManagement.Read.Directory", GlobalAdminsAsync);
        yield return new Check(AreaIdentity, "Permanent privileged role assignments", "RoleManagement.Read.Directory (PIM needs Entra ID P2)", PermanentRolesAsync);
        yield return new Check(AreaIdentity, "Users without MFA", "AuditLog.Read.All (Entra ID P1)", () => MfaAsync(admins: false));
        yield return new Check(AreaIdentity, "Admins without MFA", "AuditLog.Read.All (Entra ID P1)", () => MfaAsync(admins: true));
        yield return new Check(AreaIdentity, "Users with only SMS or voice MFA", "AuditLog.Read.All (Entra ID P1)", PhoneOnlyAsync);
        yield return new Check(AreaIdentity, "MFA required for all users", "Policy.Read.All", MfaPolicyAsync);
        yield return new Check(AreaIdentity, "Legacy authentication blocked", "Policy.Read.All", LegacyAuthAsync);
        yield return new Check(AreaIdentity, "Conditional Access policies in report-only mode", "Policy.Read.All", ReportOnlyAsync);
        yield return new Check(AreaIdentity, "Risky users", "IdentityRiskyUser.Read.All (Entra ID P2)",
            () => RiskyAsync(Graph + "identityProtection/riskyUsers?$filter=riskState eq 'atRisk'&$select=userPrincipalName,riskLevel", "userPrincipalName", "user"));
        yield return new Check(AreaIdentity, "Risky service principals", "IdentityRiskyServicePrincipal.Read.All (Workload ID Premium)",
            () => RiskyAsync(Graph + "identityProtection/riskyServicePrincipals?$filter=riskState eq 'atRisk'", "displayName", "service principal"));
        yield return new Check(AreaIdentity, "Stale users (no sign-in for 90 days)", "User.Read.All, AuditLog.Read.All (Entra ID P1)", () => StaleAsync("Users", "User"));
        yield return new Check(AreaIdentity, "Stale guests (no sign-in for 90 days)", "User.Read.All, AuditLog.Read.All (Entra ID P1)", () => StaleAsync("Users", "Guest"));
        yield return new Check(AreaIdentity, "Stale devices (no activity for 90 days)", "Device.Read.All, DeviceManagementManagedDevices.Read.All",
            () => StaleAsync("devices", "Entra device", "Intune device"));
        yield return new Check(AreaIdentity, "Disabled accounts with licences", "User.Read.All", DisabledLicensedAsync);
        yield return new Check(AreaIdentity, "Disabled accounts with admin roles", "RoleManagement.Read.Directory, User.Read.All",
            () => AdminAccountsAsync(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("accountEnabled", out var e) && e.ValueKind == JsonValueKind.False,
                "disabled account", "No admin role is held by a disabled account.", "Remove the roles of disabled accounts"));
        yield return new Check(AreaIdentity, "Admin accounts synced from on-premises", "RoleManagement.Read.Directory, User.Read.All",
            () => AdminAccountsAsync(a => Flag(a, "onPremisesSyncEnabled"),
                "synced account", "All admins are cloud-only accounts.", "Use cloud-only accounts for admin roles, so a compromise of Active Directory does not reach the tenant"));
        yield return new Check(AreaIdentity, "Guest invitations", "Policy.Read.All", GuestInvitesAsync);
        yield return new Check(AreaIdentity, "Microsoft 365 groups without owners", "Group.Read.All", OwnerlessGroupsAsync);
        yield return new Check(AreaIdentity, "Dynamic group processing", "Group.Read.All", DynamicGroupsAsync);
        yield return new Check(AreaIdentity, "Group licensing errors", "Group.Read.All", GroupLicenseErrorsAsync);
    }

    private Task<List<JsonElement>> RoleAssignmentsAsync() =>
        List(Graph + "roleManagement/directory/roleAssignments?$select=principalId,roleDefinitionId");

    private async Task<HealthOutcome> GlobalAdminsAsync()
    {
        // Members of a group that holds the role are counted one by one: a group is not one administrator.
        var holders = (await PrivilegedHoldersAsync()).Where(h => h.RoleId == GlobalAdministrator).ToList();
        var active = holders.Select(h => h.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var viaGroups = holders.Where(h => h.Group is not null).Select(h => h.Group!).Distinct().ToList();
        var eligible = await Optional(() => List(Graph + $"roleManagement/directory/roleEligibilitySchedules?$filter=roleDefinitionId eq '{GlobalAdministrator}'"));
        var pim = eligible is null ? "PIM eligibility could not be read (it needs Entra ID P2 and RoleManagement.Read.Directory)." : $"{Count(eligible.Count, "more is", "more are")} eligible through PIM.";

        if (viaGroups.Count > 0)
        {
            pim = $"Counted with the members of {Names(viaGroups)}. {pim}";
        }

        return active is >= 2 and <= 4
            ? HealthOutcome.Pass($"{Count(active, "active Global Administrator")}. {pim}")
            : HealthOutcome.Issue(active < 2
                ? $"Only {Count(active, "active Global Administrator")}. Keep at least two, such as two emergency access accounts. {pim}"
                : $"{Count(active, "active Global Administrator")}. Microsoft recommends fewer than five; use less privileged roles or PIM. {pim}");
    }

    private async Task<HealthOutcome> PermanentRolesAsync()
    {
        var instances = await Optional(() => List(Graph + "roleManagement/directory/roleAssignmentScheduleInstances?$select=principalId,roleDefinitionId,assignmentType,endDateTime"));
        if (instances is null)
        {
            return HealthOutcome.NotApplicable("Privileged Identity Management could not be read. It needs Entra ID P2, without which every role assignment is permanent, and RoleManagement.Read.Directory.");
        }

        var permanent = instances.Where(i => PrivilegedRoles.ContainsKey(Text(i, "roleDefinitionId") ?? string.Empty)
            && Same(Text(i, "assignmentType"), "Assigned") && Date(i, "endDateTime") is null).ToList();

        // Two permanent Global Administrators are expected: the emergency access accounts.
        return permanent.Count <= 2
            ? HealthOutcome.Pass($"{Count(permanent.Count, "permanent assignment")} of privileged roles; the others are eligible or time-bound in PIM.")
            : HealthOutcome.Issue($"{Count(permanent.Count, "permanent assignment")} of privileged roles. Make them eligible in PIM, except the emergency access accounts.");
    }

    private Task<List<JsonElement>> RegistrationsAsync() => List(Graph + "reports/authenticationMethods/userRegistrationDetails?$top=999");

    private async Task<HealthOutcome> MfaAsync(bool admins)
    {
        var users = (await RegistrationsAsync()).Where(u => admins ? Flag(u, "isAdmin") : Same(Text(u, "userType"), "member")).ToList();
        var missing = users.Where(u => !Flag(u, "isMfaRegistered")).Select(u => Text(u, "userPrincipalName") ?? "?").ToList();
        var who = admins ? "admin" : "member user";
        return missing.Count == 0
            ? HealthOutcome.Pass($"All {Count(users.Count, who)} have registered an MFA method.")
            : HealthOutcome.Issue($"{Count(missing.Count, who)} without an MFA method: {Names(missing)}.");
    }

    private async Task<HealthOutcome> PhoneOnlyAsync()
    {
        var phoneOnly = (await RegistrationsAsync())
            .Where(u => Strings(u, "methodsRegistered") is { Count: > 0 } methods && methods.All(PhoneMethods.Contains))
            .Select(u => Text(u, "userPrincipalName") ?? "?").ToList();
        return phoneOnly.Count == 0
            ? HealthOutcome.Pass("No user relies on SMS or voice calls alone.")
            : HealthOutcome.Issue($"{Count(phoneOnly.Count, "user")} can sign in with SMS or voice only, which can be intercepted: {Names(phoneOnly)}. Move them to the Authenticator app or a passkey.");
    }

    private Task<List<JsonElement>> PoliciesAsync() => List(Graph + "identity/conditionalAccess/policies");

    private async Task<bool> SecurityDefaultsAsync() =>
        Flag(await Item(Graph + "policies/identitySecurityDefaultsEnforcementPolicy"), "isEnabled");

    private static bool Enabled(JsonElement policy) => Same(Text(policy, "state"), "enabled");

    private static bool ForAllUsers(JsonElement policy) =>
        Child(policy, "conditions") is { } c && Child(c, "users") is { } users && Strings(users, "includeUsers").Contains("All", StringComparer.OrdinalIgnoreCase);

    private static List<string> GrantControls(JsonElement policy) =>
        Child(policy, "grantControls") is { } grant ? Strings(grant, "builtInControls") : new List<string>();

    private async Task<HealthOutcome> MfaPolicyAsync()
    {
        if (await SecurityDefaultsAsync())
        {
            return HealthOutcome.Pass("Security defaults are on, so every user must register and use MFA.");
        }

        var requiring = (await PoliciesAsync()).Where(p => Enabled(p) && ForAllUsers(p)
            && (GrantControls(p).Contains("mfa", StringComparer.OrdinalIgnoreCase)
                || Child(p, "grantControls") is { } g && Child(g, "authenticationStrength") is not null)
            && Child(p, "conditions") is { } c && Child(c, "applications") is { } apps
            && Strings(apps, "includeApplications").Contains("All", StringComparer.OrdinalIgnoreCase))
            .ToList();
        return requiring.Count > 0
            ? await CoverageAsync(requiring, "Required by", "MFA is not required for")
            : HealthOutcome.Issue("No enabled Conditional Access policy requires MFA for all users and all apps, and security defaults are off.");
    }

    /// <summary>
    /// Whether policies that apply to all users really reach everyone. Someone excluded from one policy is still
    /// covered by another that does not exclude them, so only exclusions shared by every policy are gaps. Up to two
    /// excluded users are expected: the emergency access accounts.
    /// </summary>
    private async Task<HealthOutcome> CoverageAsync(List<JsonElement> policies, string coveredBy, string gap)
    {
        var names = Names(policies.Select(p => Text(p, "displayName") ?? "?"));
        var perPolicy = policies.Select(Exclusions).ToList();
        if (perPolicy.Any(e => e.Count == 0))
        {
            return HealthOutcome.Pass($"{coveredBy}: {names}, with no exclusions.");
        }

        var shared = perPolicy.Skip(1).Aggregate(perPolicy[0].ToHashSet(), (all, next) => { all.IntersectWith(next); return all; });
        if (shared.Count == 0)
        {
            return HealthOutcome.Pass($"{coveredBy}: {names}. Each excludes someone, but nobody is excluded from all of them.");
        }

        var described = new List<string>();
        foreach (var (kind, id) in shared.OrderBy(e => e.Kind, StringComparer.Ordinal))
        {
            described.Add(await DescribeExclusionAsync(kind, id));
        }

        var details = $"{coveredBy}: {names}. {gap}: {Names(described)}.";
        return shared.All(e => e.Kind == "user") && shared.Count <= 2
            ? HealthOutcome.Pass($"{details} Make sure these are the emergency access accounts.")
            : HealthOutcome.Issue($"{details} Exclude only the emergency access accounts.");
    }

    /// <summary>Who a policy leaves out: users, groups, roles, guests and apps.</summary>
    private static HashSet<(string Kind, string Id)> Exclusions(JsonElement policy)
    {
        var excluded = new HashSet<(string Kind, string Id)>();
        if (Child(policy, "conditions") is not { } conditions)
        {
            return excluded;
        }

        if (Child(conditions, "users") is { } users)
        {
            excluded.UnionWith(Strings(users, "excludeUsers").Select(id => ("user", id)));
            excluded.UnionWith(Strings(users, "excludeGroups").Select(id => ("group", id)));
            excluded.UnionWith(Strings(users, "excludeRoles").Select(id => ("role", id)));
            if (Child(users, "excludeGuestsOrExternalUsers") is not null)
            {
                excluded.Add(("guests", "guests or external users"));
            }
        }
        if (Child(conditions, "applications") is { } apps)
        {
            excluded.UnionWith(Strings(apps, "excludeApplications").Select(id => ("app", id)));
        }

        return excluded;
    }

    /// <summary>A readable name for an exclusion; its ID when the name cannot be read, so the gap is still shown.</summary>
    private async Task<string> DescribeExclusionAsync(string kind, string id)
    {
        var url = kind switch
        {
            "user" => Graph + $"users/{Uri.EscapeDataString(id)}?$select=displayName,userPrincipalName",
            "group" => Graph + $"groups/{Uri.EscapeDataString(id)}?$select=displayName",
            "role" => Graph + $"roleManagement/directory/roleDefinitions/{Uri.EscapeDataString(id)}?$select=displayName",
            "app" => Graph + $"servicePrincipals(appId='{Uri.EscapeDataString(id)}')?$select=displayName",
            _ => null
        };
        if (url is null)
        {
            return id;
        }

        try
        {
            return $"{Text(await Item(url), "displayName") ?? id} ({kind})";
        }
        catch (HttpRequestException ex) when (!_ct.IsCancellationRequested && ex.StatusCode is not HttpStatusCode.TooManyRequests)
        {
            return $"{id} ({kind})";
        }
    }

    private async Task<HealthOutcome> LegacyAuthAsync()
    {
        if (await SecurityDefaultsAsync())
        {
            return HealthOutcome.Pass("Security defaults are on, which block legacy authentication.");
        }

        var blocking = (await PoliciesAsync()).Where(p => Enabled(p) && ForAllUsers(p)
            && GrantControls(p).Contains("block", StringComparer.OrdinalIgnoreCase)
            && Child(p, "conditions") is { } c && Strings(c, "clientAppTypes") is var types
            && types.Contains("exchangeActiveSync", StringComparer.OrdinalIgnoreCase) && types.Contains("other", StringComparer.OrdinalIgnoreCase))
            .ToList();
        return blocking.Count > 0
            ? await CoverageAsync(blocking, "Blocked by", "Legacy authentication is not blocked for")
            : HealthOutcome.Issue("No enabled Conditional Access policy blocks legacy authentication (Exchange ActiveSync and other clients) for all users.");
    }

    private async Task<HealthOutcome> ReportOnlyAsync()
    {
        var policies = await PoliciesAsync();
        if (policies.Count == 0)
        {
            return HealthOutcome.NotApplicable("Conditional Access is not used.");
        }

        var reportOnly = policies.Where(p => Same(Text(p, "state"), "enabledForReportingButNotEnforced")).Select(p => Text(p, "displayName") ?? "?").ToList();
        return reportOnly.Count == 0
            ? HealthOutcome.Pass($"None of the {Count(policies.Count, "policy", "policies")} is in report-only mode.")
            : HealthOutcome.Issue($"{Count(reportOnly.Count, "policy", "policies")} in report-only mode, so not enforced: {Names(reportOnly)}.");
    }

    private async Task<HealthOutcome> RiskyAsync(string url, string nameField, string kind)
    {
        var risky = await List(url);
        return risky.Count == 0
            ? HealthOutcome.Pass($"No {kind} is at risk.")
            : HealthOutcome.Issue($"{Count(risky.Count, kind)} at risk and not remediated or dismissed: "
                + Names(risky.Select(r => $"{Text(r, nameField) ?? "?"} ({Text(r, "riskLevel") ?? "?"})")) + ".");
    }

    private bool Uses(string product) => UsedProducts is null || UsedProducts.Contains(product);

    private async Task<HealthOutcome> StaleAsync(string area, params string[] types)
    {
        _stale ??= new Lazy<Task<CleanupResult>>(() =>
            new CleanupService(() => _token(AppOnlyAuthService.GraphResource, _ct), _http).SearchAsync(
                new CleanupOptions(Uses(Products.EntraP1), true, Uses(Products.Intune), false), _now, _ct));
        var result = await _stale.Value;
        if (result.Failures.FirstOrDefault(f => f.Contains(area, StringComparison.OrdinalIgnoreCase)) is { } failure)
        {
            return HealthOutcome.NotApplicable("Could not be checked: " + failure);
        }

        var stale = result.Items.Where(i => types.Contains(i.Type)).ToList();
        return stale.Count == 0
            ? HealthOutcome.Pass("None found.")
            : HealthOutcome.Issue($"{stale.Count:N0} found, such as {Names(stale.Select(i => i.Name))}. See the Cleanup report tab for the full list.");
    }

    private async Task<HealthOutcome> DisabledLicensedAsync()
    {
        var disabled = await List(Graph + "users?$filter=accountEnabled eq false&$select=displayName,assignedLicenses&$count=true&$top=999", eventual: true);
        var licensed = disabled.Where(u => Array(u, "assignedLicenses").Count > 0).Select(u => Text(u, "displayName") ?? "?").ToList();
        return licensed.Count == 0
            ? HealthOutcome.Pass($"None of the {Count(disabled.Count, "disabled account")} holds a licence.")
            : HealthOutcome.Issue($"{Count(licensed.Count, "disabled account")} still {(licensed.Count == 1 ? "holds" : "hold")} licences: {Names(licensed)}. Remove them to free the licences, unless the mailbox must be kept.");
    }

    private async Task<HealthOutcome> AdminAccountsAsync(Func<JsonElement, bool> match, string kind, string pass, string advice)
    {
        // Admins through a group are included, named with the group, so a disabled or synced member is not missed.
        var found = (await PrivilegedHoldersAsync())
            .Where(h => h.User is { } u && match(u))
            .Select(h => (Text(h.User!.Value, "displayName") ?? "?") + (h.Group is null ? string.Empty : $" (through {h.Group})"))
            .Distinct().ToList();
        return found.Count == 0
            ? HealthOutcome.Pass(pass)
            : HealthOutcome.Issue($"{Count(found.Count, kind)} with admin roles: {Names(found)}. {advice}.");
    }

    private async Task<HealthOutcome> GuestInvitesAsync()
    {
        var who = Text(await AuthorizationPolicyAsync(), "allowInvitesFrom");
        return who switch
        {
            "everyone" => HealthOutcome.Issue("Anyone, including guests, can invite guests. Limit it to members or to admins and the Guest Inviter role."),
            "none" => HealthOutcome.Pass("Nobody can invite guests, not even admins."),
            "adminsAndGuestInviters" => HealthOutcome.Pass("Only admins and users with the Guest Inviter role can invite guests."),
            _ => HealthOutcome.Pass("Members and admins can invite guests; guests cannot.")
        };
    }

    private Task<JsonElement> AuthorizationPolicyAsync() => Item(Graph + "policies/authorizationPolicy");

    private async Task<HealthOutcome> OwnerlessGroupsAsync()
    {
        var groups = await List(Graph + "groups?$filter=groupTypes/any(c:c eq 'Unified')&$select=displayName&$expand=owners($select=id)");
        var ownerless = groups.Where(g => Array(g, "owners").Count == 0).Select(g => Text(g, "displayName") ?? "?").ToList();
        return ownerless.Count == 0
            ? HealthOutcome.Pass($"All {Count(groups.Count, "Microsoft 365 group")} have an owner.")
            : HealthOutcome.Issue($"{Count(ownerless.Count, "Microsoft 365 group")} without an owner, so nobody manages their members and content: {Names(ownerless)}.");
    }

    private async Task<HealthOutcome> DynamicGroupsAsync()
    {
        var groups = await List(Beta + "groups?$filter=groupTypes/any(c:c eq 'DynamicMembership')&$select=displayName,membershipRuleProcessingState,membershipRuleProcessingStatus");
        if (groups.Count == 0)
        {
            return HealthOutcome.NotApplicable("No dynamic groups.");
        }

        var broken = groups.Where(g => Same(Text(g, "membershipRuleProcessingState"), "Paused")
                || Child(g, "membershipRuleProcessingStatus") is { } s && (Text(s, "status") ?? string.Empty).Contains("Fail", StringComparison.OrdinalIgnoreCase))
            .Select(g => Text(g, "displayName") ?? "?").ToList();
        return broken.Count == 0
            ? HealthOutcome.Pass($"All {Count(groups.Count, "dynamic group")} are processing their rules.")
            : HealthOutcome.Issue($"Paused or failing: {Names(broken)}. Their members are not updated.");
    }

    private async Task<HealthOutcome> GroupLicenseErrorsAsync()
    {
        var groups = await List(Graph + "groups?$filter=hasMembersWithLicenseErrors eq true&$select=displayName");
        return groups.Count == 0
            ? HealthOutcome.Pass("No group has members with licence assignment errors.")
            : HealthOutcome.Issue($"Members could not get their licences from: {Names(groups.Select(g => Text(g, "displayName") ?? "?"))}.");
    }
}
