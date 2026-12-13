using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// Identity: Conditional Access policies beyond MFA, default user permissions, cross-tenant access, and admin roles held
// through groups.
public sealed partial class HealthCheckService
{
    private const string PhishingResistantStrength = "00000000-0000-0000-0000-000000000004";
    private const string GuestSameAsMember = "a0b1b346-4d3e-4e8b-98f8-753987be4970";
    private const string GuestLimited = "10dae51f-b6af-4016-8d66-8c2a99b929b3";
    private const string GuestRestricted = "2af84b1e-32c8-42b7-82bc-daa82404023b";

    /// <summary>Sign-in methods that cannot be phished: passkeys and security keys, Windows Hello, certificates.</summary>
    private static readonly HashSet<string> PhishingResistantMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "fido2", "windowsHelloForBusiness", "x509CertificateMultiFactor"
    };

    /// <summary>
    /// One holder of a privileged role. Key is the user's (or other principal's) ID, so someone holding a role both
    /// directly and through a group is counted once. Group names the group the role came through.
    /// </summary>
    private sealed record RoleHolder(string RoleId, string Key, JsonElement? User, string? Group, string? GroupId);

    private Lazy<Task<List<RoleHolder>>>? _holders;

    private IEnumerable<Check> PolicyChecks()
    {
        yield return new Check(AreaIdentity, "Admin roles given to groups", "RoleManagement.Read.Directory, Group.Read.All", AdminGroupsAsync);
        yield return new Check(AreaIdentity, "Phishing-resistant MFA for admins", "Policy.Read.All", PhishingResistantAdminsAsync);
        yield return new Check(AreaIdentity, "Device code sign-in blocked", "Policy.Read.All", DeviceCodeAsync);
        yield return new Check(AreaIdentity, "User risk policy", "Policy.Read.All (Entra ID P2)",
            () => RiskPolicyAsync("userRiskLevels", "user risk", "Users at high risk must change their password, or are blocked."));
        yield return new Check(AreaIdentity, "Sign-in risk policy", "Policy.Read.All (Entra ID P2)",
            () => RiskPolicyAsync("signInRiskLevels", "sign-in risk", "Risky sign-ins must pass MFA, or are blocked."));
        yield return new Check(AreaIdentity, "App registration by users", "Policy.Read.All", AppRegistrationAsync);
        yield return new Check(AreaIdentity, "Tenant creation by users", "Policy.Read.All", TenantCreationAsync);
        yield return new Check(AreaIdentity, "Guest user access", "Policy.Read.All", GuestAccessAsync);
        yield return new Check(AreaIdentity, "Cross-tenant access defaults", "Policy.Read.All", CrossTenantAsync);
    }

    /// <summary>Everyone holding a privileged role, with the members of groups that hold one listed one by one.</summary>
    private Task<List<RoleHolder>> PrivilegedHoldersAsync()
    {
        _holders ??= new Lazy<Task<List<RoleHolder>>>(async () =>
        {
            var holders = new List<RoleHolder>();
            var principals = new Dictionary<string, List<RoleHolder>>(StringComparer.OrdinalIgnoreCase);
            foreach (var assignment in (await RoleAssignmentsAsync()).Where(a => PrivilegedRoles.ContainsKey(Text(a, "roleDefinitionId") ?? string.Empty)))
            {
                var roleId = Text(assignment, "roleDefinitionId")!;
                var id = Text(assignment, "principalId") ?? string.Empty;
                if (!principals.TryGetValue(id, out var resolved))
                {
                    resolved = await ResolvePrincipalAsync(id);
                    principals[id] = resolved;
                }
                holders.AddRange(resolved.Select(h => h with { RoleId = roleId }));
            }
            return holders;
        });
        return _holders.Value;
    }

    /// <summary>
    /// A role holder is a user, a group (whose members hold the role) or a service principal. Only "not found" moves on
    /// to the next kind: a missing permission must show as n/a, not as no admins.
    /// </summary>
    private async Task<List<RoleHolder>> ResolvePrincipalAsync(string id)
    {
        var escaped = Uri.EscapeDataString(id);
        if (await IfExists(async () => (object)await Item(Graph + $"users/{escaped}?$select=id,displayName,accountEnabled,onPremisesSyncEnabled")) is JsonElement user)
        {
            return new List<RoleHolder> { new(string.Empty, id, user, null, null) };
        }
        if (await IfExists(async () => (object)await Item(Graph + $"groups/{escaped}?$select=id,displayName")) is JsonElement group)
        {
            var name = Text(group, "displayName") ?? id;
            var members = await List(Graph + $"groups/{escaped}/transitiveMembers/microsoft.graph.user?$select=id,displayName,accountEnabled,onPremisesSyncEnabled");
            return members.Select(m => new RoleHolder(string.Empty, Text(m, "id") ?? Guid.NewGuid().ToString(), m, name, id)).ToList();
        }

        // A service principal: it holds the role itself.
        return new List<RoleHolder> { new(string.Empty, id, null, null, null) };
    }

    private async Task<HealthOutcome> AdminGroupsAsync()
    {
        var groups = (await PrivilegedHoldersAsync()).Where(h => h.GroupId is not null).GroupBy(h => h.GroupId!).ToList();
        if (groups.Count == 0)
        {
            // A group with no members has no holders, so also look at the assignments for groups.
            return HealthOutcome.Pass("No privileged role is assigned to a group with members.");
        }

        var described = new List<string>();
        var owned = new List<string>();
        foreach (var group in groups)
        {
            var name = group.First().Group!;
            var roles = group.Select(h => PrivilegedRoles[h.RoleId]).Distinct();
            var members = group.Select(h => h.Key).Distinct().Count();
            described.Add($"{name} ({string.Join(", ", roles)}; {Count(members, "member")})");
            var owners = await List(Graph + $"groups/{Uri.EscapeDataString(group.Key)}/owners?$select=displayName");
            if (owners.Count > 0)
            {
                owned.Add($"{name} (owners: {Names(owners.Select(o => Text(o, "displayName") ?? "?"))})");
            }
        }

        // An owner of a role-assignable group can add members, and so give the role to anyone.
        return owned.Count > 0
            ? HealthOutcome.Issue($"Owners can add members, and so give these roles: {Names(owned)}. Remove the owners, or manage membership with PIM for Groups. Groups: {Names(described)}.")
            : HealthOutcome.Pass($"Roles through groups, counted per member in the other admin checks: {Names(described)}.");
    }

    private static bool IsPhishingResistant(JsonElement policy)
    {
        if (Child(policy, "grantControls") is not { } grant || Child(grant, "authenticationStrength") is not { } strength)
        {
            return false;
        }

        var methods = Strings(strength, "allowedCombinations");
        return Same(Text(strength, "id"), PhishingResistantStrength)
            || methods.Count > 0 && methods.All(m => m.Split(',').All(PhishingResistantMethods.Contains));
    }

    private async Task<HealthOutcome> PhishingResistantAdminsAsync()
    {
        var policies = (await PoliciesAsync()).Where(p => Enabled(p) && IsPhishingResistant(p)
            && Child(p, "conditions") is { } c && Child(c, "applications") is { } apps
            && Strings(apps, "includeApplications").Contains("All", StringComparer.OrdinalIgnoreCase)).ToList();

        // A role is covered by a policy for all users, or one that includes the role and does not exclude it.
        var uncovered = PrivilegedRoles.Where(role => !policies.Any(p => Child(p, "conditions") is { } c && Child(c, "users") is { } users
                && (ForAllUsers(p) || Strings(users, "includeRoles").Contains(role.Key, StringComparer.OrdinalIgnoreCase))
                && !Strings(users, "excludeRoles").Contains(role.Key, StringComparer.OrdinalIgnoreCase)))
            .Select(role => role.Value).ToList();
        if (policies.Count == 0)
        {
            return HealthOutcome.Issue("No enabled Conditional Access policy requires phishing-resistant MFA (passkeys, Windows Hello or certificates) for admins. Ordinary MFA can be phished.");
        }
        if (uncovered.Count > 0)
        {
            return HealthOutcome.Issue($"Phishing-resistant MFA is not required for these privileged roles: {Names(uncovered)}.");
        }

        return await CoverageAsync(policies, "Required for every privileged role by", "Phishing-resistant MFA is not required for");
    }

    private async Task<HealthOutcome> DeviceCodeAsync()
    {
        var blocking = (await PoliciesAsync()).Where(p => Enabled(p) && ForAllUsers(p)
            && GrantControls(p).Contains("block", StringComparer.OrdinalIgnoreCase)
            && Child(p, "conditions") is { } c && Child(c, "authenticationFlows") is { } flows
            && (Text(flows, "transferMethods") ?? string.Empty).Contains("deviceCodeFlow", StringComparison.OrdinalIgnoreCase)).ToList();
        return blocking.Count > 0
            ? await CoverageAsync(blocking, "Blocked by", "Device code sign-in is not blocked for")
            : HealthOutcome.Issue("No enabled Conditional Access policy blocks device code sign-in for all users. Phishing campaigns use it to get tokens without a password; block it, except for the users who need it.");
    }

    private async Task<HealthOutcome> RiskPolicyAsync(string levels, string what, string pass)
    {
        // A policy acts on risk when it covers high risk and requires something: a password change, MFA, remediation or a block.
        var acting = (await PoliciesAsync()).Where(p => Enabled(p) && ForAllUsers(p)
            && Child(p, "conditions") is { } c && Strings(c, levels).Contains("high", StringComparer.OrdinalIgnoreCase)
            && (GrantControls(p).Any(g => g is "block" or "mfa" or "passwordChange" or "riskRemediation")
                || Child(p, "grantControls") is { } grant && Child(grant, "authenticationStrength") is not null)).ToList();
        if (acting.Count == 0)
        {
            return HealthOutcome.Issue($"No enabled Conditional Access policy acts on high {what} for all users, so risk detections change nothing. {pass}");
        }

        var outcome = await CoverageAsync(acting, "Handled by", $"High {what} is not handled for");
        return outcome with { Details = $"{pass} {outcome.Details}" };
    }

    private async Task<HealthOutcome> AppRegistrationAsync()
    {
        var permissions = Child(await AuthorizationPolicyAsync(), "defaultUserRolePermissions");
        return permissions is { } p && Flag(p, "allowedToCreateApps")
            ? HealthOutcome.Issue("Any user can register apps, and give them secrets that keep working after the user leaves. Turn it off, and let the Application Developer role do it.")
            : HealthOutcome.Pass("Only admins and the Application Developer role can register apps.");
    }

    private async Task<HealthOutcome> TenantCreationAsync()
    {
        var permissions = Child(await AuthorizationPolicyAsync(), "defaultUserRolePermissions");
        return permissions is { } p && Flag(p, "allowedToCreateTenants")
            ? HealthOutcome.Issue("Any user can create new Entra ID tenants, outside your control. Turn it off.")
            : HealthOutcome.Pass("Users cannot create tenants.");
    }

    private async Task<HealthOutcome> GuestAccessAsync()
    {
        return Text(await AuthorizationPolicyAsync(), "guestUserRoleId")?.ToLowerInvariant() switch
        {
            GuestSameAsMember => HealthOutcome.Issue("Guests have the same access to the directory as members: they can list every user, group and app. Limit it."),
            GuestLimited => HealthOutcome.Pass("Guests have limited access to the directory (the default). Restricted access is stricter."),
            GuestRestricted => HealthOutcome.Pass("Guests can see only their own profile (restricted access)."),
            _ => HealthOutcome.NotApplicable("The guest access level could not be read.")
        };
    }

    private async Task<HealthOutcome> CrossTenantAsync()
    {
        var defaults = await Item(Graph + "policies/crossTenantAccessPolicy/default");
        var trusted = new List<string>();
        if (Child(defaults, "inboundTrust") is { } trust)
        {
            if (Flag(trust, "isMfaAccepted"))
            {
                trusted.Add("MFA");
            }
            if (Flag(trust, "isCompliantDeviceAccepted"))
            {
                trusted.Add("compliant devices");
            }
            if (Flag(trust, "isHybridAzureADJoinedDeviceAccepted"))
            {
                trusted.Add("hybrid joined devices");
            }
        }

        var problems = new List<string>();
        if (trusted.Count > 0)
        {
            problems.Add($"Guests' {string.Join(", ", trusted)} from every other tenant {(trusted.Count == 1 ? "is" : "are")} trusted, so their Conditional Access, not yours, decides. Trust them only for partner tenants you know.");
        }
        if (Child(defaults, "b2bDirectConnectInbound") is { } direct && Child(direct, "usersAndGroups") is { } users && Same(Text(users, "accessType"), "allowed"))
        {
            problems.Add("Users of every other tenant can reach Teams shared channels (B2B direct connect). Allow it only for partner tenants.");
        }

        var partners = await List(Graph + "policies/crossTenantAccessPolicy/partners?$select=tenantId");
        var configured = partners.Count > 0 ? $" {Count(partners.Count, "partner tenant")} {(partners.Count == 1 ? "has" : "have")} separate settings." : string.Empty;
        return problems.Count > 0
            ? HealthOutcome.Issue(string.Join(" ", problems) + configured)
            : HealthOutcome.Pass($"Other tenants' MFA and device claims are not trusted by default, and B2B direct connect is blocked.{configured}");
    }
}
