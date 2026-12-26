using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// What the user can reach and what changed around them: admin roles, security info changes, inbox rules, consented
// apps, sign-ins from new countries and OneDrive storage.
public sealed partial class UserCheckService
{
    /// <summary>Sign-ins this far back are the history that new countries are compared with.</summary>
    private const int CountryHistoryDays = 30;

    /// <summary>Delegated permissions that reach the user's mail, files, chats or contacts, or can change things.</summary>
    [GeneratedRegex(@"^(Mail|Files|Sites|Notes|Contacts|MailboxSettings|Chat|ChannelMessage|Calendars)\.|ReadWrite|^EWS\.|^full_access_as_user$|^(IMAP|POP|SMTP)\.", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveScope();

    /// <summary>Audit activities that change how the user signs in: passwords and MFA methods (security info).</summary>
    [GeneratedRegex(@"password|security info|authentication method", RegexOptions.IgnoreCase)]
    private static partial Regex SecurityChange();

    private IEnumerable<Check> AccessChecks(string id)
    {
        yield return new Check(UserArea, "Admin roles", "RoleManagement.Read.Directory, Group.Read.All", () => AdminRolesAsync(id));
        yield return new Check(UserArea, $"Password and sign-in method changes (last {AuditDays} days)", "AuditLog.Read.All", SecurityChangesAsync);
        yield return new Check(UserArea, "Suspicious inbox rules", "MailboxSettings.Read, Domain.Read.All", () => InboxRulesAsync(id));
        yield return new Check(UserArea, "Apps the user consented to", "DelegatedPermissionGrant.Read.All, Application.Read.All", () => ConsentedAppsAsync(id));
        yield return new Check(UserArea, $"Sign-ins from new countries (last {SignInDays} days)", "AuditLog.Read.All (Entra ID P1)", () => NewCountriesAsync(id));
        yield return new Check(UserArea, "OneDrive storage", "Sites.Read.All", () => OneDriveStorageAsync(id));
    }

    /// <summary>The user's OneDrive storage against its limit: 90% or more is an issue, because a full OneDrive stops syncing.</summary>
    private async Task<HealthOutcome> OneDriveStorageAsync(string id)
    {
        // Only "not found" means no OneDrive; a refusal passes on, so a missing permission shows as n/a.
        var drive = await IfExists(async () =>
        {
            using var document = await _graph.GetAsync(Graph + $"users/{id}/drive?$select=quota", _ct);
            return (object)document.RootElement.Clone();
        });
        if (drive is not JsonElement found)
        {
            return HealthOutcome.NotApplicable("The user has no OneDrive. It is created the first time they open it.");
        }
        if (Quota(found) is not { } quota)
        {
            return HealthOutcome.NotApplicable("Microsoft Graph gives no storage limit for this OneDrive.");
        }

        var usage = $"{Size(quota.Used)} of {Size(quota.Total)} ({Percent(quota.Used, quota.Total)}%)";
        return quota.Used >= StorageWarningShare * quota.Total
            ? HealthOutcome.Issue($"OneDrive uses {usage}. A full OneDrive no longer accepts or syncs files: raise its limit, or ask the user to delete files.")
            : HealthOutcome.Pass($"OneDrive uses {usage}, under {StorageWarningPercent} of its limit.");
    }

    private async Task<HealthOutcome> AdminRolesAsync(string id)
    {
        // Roles come directly or through any group the user is in, also nested ones.
        var groups = (await _graph.GetAllAsync(Graph + $"users/{id}/transitiveMemberOf/microsoft.graph.group?$select=id,displayName", _ct))
            .Where(g => Text(g, "id") is not null).ToDictionary(g => Text(g, "id")!, g => Text(g, "displayName") ?? "?", StringComparer.OrdinalIgnoreCase);
        var assignments = (await _graph.GetAllAsync(Graph + "roleManagement/directory/roleAssignments?$select=principalId,roleDefinitionId", _ct))
            .Where(a => Same(Text(a, "principalId"), id) || groups.ContainsKey(Text(a, "principalId") ?? string.Empty)).ToList();

        // PIM eligibility needs Entra ID P2; without it, the active roles are still shown.
        var eligible = Uses(Products.EntraP2)
            ? await Optional(() => _graph.GetAllAsync(Graph + $"roleManagement/directory/roleEligibilitySchedules?$filter=principalId eq '{id}'", _ct))
            : new List<JsonElement>();
        if (assignments.Count == 0 && eligible is { Count: 0 })
        {
            return HealthOutcome.Pass("The user holds no admin role.");
        }

        var names = await RoleNamesAsync();
        string Name(string? roleId) => roleId is not null && names.TryGetValue(roleId, out var name) ? name : roleId ?? "?";
        var held = assignments.Select(a => (Role: Text(a, "roleDefinitionId"),
                Text: Name(Text(a, "roleDefinitionId")) + (groups.TryGetValue(Text(a, "principalId") ?? string.Empty, out var group) ? $" (through {group})" : string.Empty)))
            .Concat((eligible ?? new List<JsonElement>()).Select(e => (Role: Text(e, "roleDefinitionId"), Text: Name(Text(e, "roleDefinitionId")) + " (eligible in PIM)")))
            .ToList();
        var privileged = held.Where(h => PrivilegedRoles.ContainsKey(h.Role ?? string.Empty)).Select(h => h.Text).Distinct().ToList();
        var note = eligible is null ? " PIM eligibility could not be read." : string.Empty;

        return privileged.Count > 0
            ? HealthOutcome.Issue($"Holds privileged roles: {Names(privileged)}. A compromise of this account reaches much of the tenant: it should be used only for admin work, with phishing-resistant MFA.{note}")
            : HealthOutcome.Pass($"Holds: {Names(held.Select(h => h.Text))}.{note}");
    }

    /// <summary>Role names by ID, for built-in and custom roles; built-in role assignments use the template ID.</summary>
    private async Task<Dictionary<string, string>> RoleNamesAsync()
    {
        var names = new Dictionary<string, string>(PrivilegedRoles, StringComparer.OrdinalIgnoreCase);
        foreach (var role in await _graph.GetAllAsync(Graph + "roleManagement/directory/roleDefinitions?$select=id,templateId,displayName", _ct))
        {
            if (Text(role, "displayName") is not { } name)
            {
                continue;
            }
            foreach (var key in new[] { Text(role, "id"), Text(role, "templateId") }.OfType<string>())
            {
                names[key] = name;
            }
        }
        return names;
    }

    private async Task<HealthOutcome> SecurityChangesAsync()
    {
        var changes = (await AuditsAsync())
            .Where(a => Same(Text(a, "result"), "success") && SecurityChange().IsMatch(Text(a, "activityDisplayName") ?? string.Empty))
            .OrderByDescending(a => Date(a, "activityDateTime"))
            .Select(a =>
            {
                var by = Child(a, "initiatedBy") is { } i
                    ? Child(i, "user") is { } u && Text(u, "userPrincipalName") is { } upn ? upn : Child(i, "app") is { } app ? Text(app, "displayName") : null
                    : null;
                var when = Date(a, "activityDateTime") is { } d ? Day(d) : "?";
                return $"{Text(a, "activityDisplayName")?.Trim()} on {when}{(by is null ? string.Empty : " by " + by)}";
            }).ToList();
        return changes.Count == 0
            ? HealthOutcome.Pass($"No password or sign-in method (MFA) changes in the last {AuditDays} days.")
            : HealthOutcome.Issue($"{Count(changes.Count, "change")}: {Names(changes)}. Confirm with the user that they made them: attackers often add their own MFA method.");
    }

    private async Task<HealthOutcome> InboxRulesAsync(string id)
    {
        var rules = await IfExists(() => _graph.GetAllAsync(Graph + $"users/{id}/mailFolders/inbox/messageRules", _ct));
        if (rules is null)
        {
            return HealthOutcome.NotApplicable("The user has no Exchange Online mailbox.");
        }

        var domains = (await _graph.GetAllAsync(Graph + "domains?$select=id", _ct)).Select(d => Text(d, "id")).OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suspicious = new List<string>();
        var forwardsInside = new List<string>();
        foreach (var rule in rules.Where(r => Flag(r, "isEnabled")))
        {
            if (Child(rule, "actions") is not { } actions)
            {
                continue;
            }

            var reasons = new List<string>();
            var recipients = new[] { "forwardTo", "forwardAsAttachmentTo", "redirectTo" }.SelectMany(a => Array(actions, a))
                .Select(r => Child(r, "emailAddress") is { } e ? Text(e, "address") : null).OfType<string>().ToList();
            var outside = recipients.Where(r => !domains.Contains(r[(r.LastIndexOf('@') + 1)..])).ToList();
            if (outside.Count > 0)
            {
                reasons.Add($"forwards to {string.Join(", ", outside)} outside the organization");
            }
            if (Flag(actions, "delete") || Flag(actions, "permanentDelete"))
            {
                reasons.Add("deletes mail");
            }
            if (Flag(actions, "markAsRead"))
            {
                reasons.Add(Text(actions, "moveToFolder") is null ? "marks mail as read" : "moves mail and marks it as read");
            }

            var name = Text(rule, "displayName") ?? "(no name)";
            if (reasons.Count > 0)
            {
                suspicious.Add($"{name} ({string.Join("; ", reasons)})");
            }
            else if (recipients.Count > 0)
            {
                forwardsInside.Add(name);
            }
        }

        var inside = forwardsInside.Count > 0 ? $" Forwarding inside the organization: {Names(forwardsInside)}." : string.Empty;
        return suspicious.Count > 0
            ? HealthOutcome.Issue($"Rules that send mail away or hide it: {Names(suspicious)}. Attackers use such rules to read or hide mail; confirm each with the user.{inside}")
            : HealthOutcome.Pass($"{Count(rules.Count, "inbox rule")}; none forwards outside the organization, deletes or hides mail.{inside}");
    }

    private async Task<HealthOutcome> ConsentedAppsAsync(string id)
    {
        var grants = await _graph.GetAllAsync(Graph + $"oauth2PermissionGrants?$filter=principalId eq '{id}'", _ct);
        if (grants.Count == 0)
        {
            return HealthOutcome.Pass("The user has not consented to any app.");
        }

        var sensitive = new List<string>();
        var other = new List<string>();
        foreach (var client in grants.GroupBy(g => Text(g, "clientId") ?? string.Empty))
        {
            var scopes = client.SelectMany(g => (Text(g, "scope") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Distinct().ToList();
            using var app = await _graph.GetAsync(Graph + $"servicePrincipals/{Uri.EscapeDataString(client.Key)}?$select=displayName,verifiedPublisher,appOwnerOrganizationId", _ct);
            var name = Text(app.RootElement, "displayName") ?? client.Key;
            var verified = Child(app.RootElement, "verifiedPublisher") is { } publisher && Text(publisher, "verifiedPublisherId") is not null
                || MicrosoftTenants.Contains(Text(app.RootElement, "appOwnerOrganizationId") ?? string.Empty);

            var risky = scopes.Where(s => SensitiveScope().IsMatch(s)).ToList();
            if (risky.Count > 0)
            {
                sensitive.Add($"{name} ({string.Join(", ", risky)}{(verified ? string.Empty : "; unverified publisher")})");
            }
            else
            {
                other.Add(name);
            }
        }

        // Consent survives a password reset: the app keeps its refresh token until the consent is removed.
        var rest = other.Count > 0 ? $" Others: {Names(other)}." : string.Empty;
        return sensitive.Count > 0
            ? HealthOutcome.Issue($"Apps with access to the user's mail, files or chats: {Names(sensitive)}. Their access survives a password reset; remove the consent of any the user does not know.{rest}")
            : HealthOutcome.Pass($"{Count(grants.GroupBy(g => Text(g, "clientId")).Count(), "app")}, none with access to mail, files or chats: {Names(other)}.");
    }

    private async Task<HealthOutcome> NewCountriesAsync(string id)
    {
        // Successful sign-ins only: a failed attempt from abroad is in "Failed sign-ins".
        var signIns = await _graph.GetAllAsync(Graph + $"auditLogs/signIns?$filter=userId eq '{id}' and createdDateTime ge {Since(CountryHistoryDays)} and status/errorCode eq 0&$top=999", _ct);
        static string? Country(JsonElement s) => Child(s, "location") is { } l ? Text(l, "countryOrRegion") is { Length: > 0 } c ? c : null : null;

        var recentFrom = _now.AddDays(-SignInDays);
        var recent = signIns.Where(s => Date(s, "createdDateTime") >= recentFrom && Country(s) is not null).ToList();
        var known = signIns.Where(s => Date(s, "createdDateTime") < recentFrom).Select(Country).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (recent.Count == 0)
        {
            return HealthOutcome.Pass($"No successful sign-ins with a location in the last {SignInDays} days.");
        }
        if (known.Count == 0)
        {
            return HealthOutcome.Pass($"Signed in from {Names(recent.Select(s => Country(s)!))}. There is no earlier sign-in history to compare with.");
        }

        var unseen = recent.Where(s => !known.Contains(Country(s)!))
            .GroupBy(s => Country(s)!, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.OrderBy(s => Date(s, "createdDateTime")).First();
                var city = Child(first, "location") is { } l ? Text(l, "city") : null;
                var when = Date(first, "createdDateTime") is { } d ? Day(d) : "?";
                return $"{g.Key}{(city is null ? string.Empty : ", " + city)} on {when} ({Text(first, "appDisplayName") ?? "unknown app"}, {Text(first, "ipAddress") ?? "unknown IP"})";
            }).ToList();
        return unseen.Count == 0
            ? HealthOutcome.Pass($"All sign-ins came from countries used before: {Names(known)}.")
            : HealthOutcome.Issue($"Successful sign-ins from countries not seen in the {CountryHistoryDays - SignInDays} days before: {Names(unseen)}. Confirm them with the user; Microsoft did not have to mark them as risky.");
    }
}
