using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace TenantLens.Services;

public sealed record DirectoryUser(string Id, string DisplayName, string UserPrincipalName, string? Mail, bool IsGuest);

/// <summary>
/// Decides whether a SharePoint permission entry applies to one user, directly or through a group,
/// and describes how. Returns null when it does not apply.
/// </summary>
public sealed class AccessMatcher
{
    public const string Direct = "Direct";

    private readonly DirectoryUser _user;
    private readonly IReadOnlyDictionary<string, string> _memberOf;
    private readonly IReadOnlyDictionary<string, string> _ownerOf;
    private readonly IReadOnlyDictionary<string, List<string>> _nesting;

    /// <param name="memberOf">Group ID to name, for every group the user is a member of, including nested membership.</param>
    /// <param name="ownerOf">Group ID to name, for the groups the user owns.</param>
    /// <param name="nesting">For nested membership: group ID to the names of the groups in between, starting with the user's direct group.</param>
    public AccessMatcher(
        DirectoryUser user,
        IReadOnlyDictionary<string, string> memberOf,
        IReadOnlyDictionary<string, string> ownerOf,
        IReadOnlyDictionary<string, List<string>>? nesting = null)
    {
        _user = user;
        _memberOf = memberOf;
        _ownerOf = ownerOf;
        _nesting = nesting ?? new Dictionary<string, List<string>>();
    }

    public bool IsGuest => _user.IsGuest;

    /// <summary>Matches a SharePoint login name (claim), as used for site users and SharePoint group members.</summary>
    public string? MatchLogin(string? loginName)
    {
        if (string.IsNullOrEmpty(loginName))
        {
            return null;
        }

        var login = loginName.ToLowerInvariant();
        var last = login[(login.LastIndexOf('|') + 1)..];

        if (login.StartsWith("i:0#.f|membership|", StringComparison.Ordinal))
        {
            return IsUser(last) ? Direct : null;
        }
        if (login.StartsWith("c:0t.c|tenant|", StringComparison.Ordinal))
        {
            return Member(last);
        }
        if (login.StartsWith("c:0o.c|federateddirectoryclaimprovider|", StringComparison.Ordinal))
        {
            // Microsoft 365 group claims: the group ID for its members, or the ID followed by _o for its owners.
            return last.EndsWith("_o", StringComparison.Ordinal) ? Owner(last[..^2]) : Member(last);
        }
        if (login.Contains("spo-grid-all-users", StringComparison.Ordinal))
        {
            return _user.IsGuest ? null : "Everyone except external users";
        }
        if (login == "c:0(.s|true")
        {
            return "Everyone";
        }

        return null;
    }

    /// <summary>Matches one identity set of a Microsoft Graph permission (not its SharePoint group).</summary>
    public string? MatchIdentitySet(JsonElement identitySet)
    {
        if (Get(identitySet, "user") is { } user
            && (Same(GetString(user, "id"), _user.Id) || IsUser(GetString(user, "email"))))
        {
            return Direct;
        }
        if (Get(identitySet, "group") is { } group && GetString(group, "id") is { } groupId && Member(groupId) is { } viaGroup)
        {
            return viaGroup;
        }
        if (Get(identitySet, "siteUser") is { } siteUser)
        {
            return MatchLogin(GetString(siteUser, "loginName"));
        }

        return null;
    }

    public bool IsUser(string? address) => Same(address, _user.UserPrincipalName) || Same(address, _user.Mail);

    private string? Member(string groupId)
    {
        if (!_memberOf.TryGetValue(groupId, out var name))
        {
            return null;
        }

        return _nesting.TryGetValue(groupId, out var between) && between.Count > 0
            ? $"Entra group '{name}' (member through {string.Join(" › ", between.Select(g => $"'{g}'"))})"
            : $"Entra group '{name}'";
    }

    private string? Owner(string groupId) =>
        _ownerOf.TryGetValue(groupId, out var name) ? $"Owner of Entra group '{name}'" : null;

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static JsonElement? Get(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Object
            ? prop
            : null;

    internal static string? GetString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}
