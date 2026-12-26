using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;

namespace TenantLens.Services;

/// <summary>Which kinds of cleanup candidates to list, and how many days without activity count as inactive.</summary>
public sealed record CleanupOptions(bool InactiveUsers, bool EntraDevices, bool IntuneDevices, bool EmptyGroups, int Days = 90);

public sealed class CleanupResult
{
    public List<CleanupItem> Items { get; } = new();

    /// <summary>Areas that could not be read, so the result may be incomplete.</summary>
    public List<string> Failures { get; } = new();
}

/// <summary>
/// Lists objects that may no longer be needed: users and devices without activity for a number of days, and groups
/// without members. It only lists them; nothing is changed or deleted.
/// </summary>
public sealed class CleanupService
{
    private const string Base = "https://graph.microsoft.com/v1.0/";

    // signInActivity needs AuditLog.Read.All and an Entra ID P1 licence. 120 is the page size Graph accepts with it.
    private const string UsersUrl = Base + "users?$select=id,displayName,userPrincipalName,accountEnabled,userType,createdDateTime,"
        + "onPremisesSyncEnabled,signInActivity&$top=120";
    private const string DevicesUrl = Base + "devices?$select=id,displayName,operatingSystem,operatingSystemVersion,trustType,"
        + "accountEnabled,approximateLastSignInDateTime,registrationDateTime,onPremisesSyncEnabled&$top=999";
    private const string ManagedDevicesUrl = Base + "deviceManagement/managedDevices?$select=id,deviceName,operatingSystem,osVersion,"
        + "userId,userPrincipalName,lastSyncDateTime,enrolledDateTime";

    // Expanding members returns at most 20 of them, which is enough to tell whether a group is empty.
    private const string GroupsUrl = Base + "groups?$select=id,displayName,groupTypes,mailEnabled,securityEnabled,createdDateTime,"
        + "onPremisesSyncEnabled&$expand=members($select=id)";

    private const string Never = "Never";
    private const string NotApplicable = "n/a";

    private static readonly HttpClient SharedHttp = new();

    private readonly GraphReader _graph;

    public CleanupService(Func<Task<string>> getToken, HttpClient? http = null)
    {
        _graph = new GraphReader(getToken, http ?? SharedHttp);
    }

    /// <param name="now">The current time; activity before now minus the option's days counts as inactive.</param>
    public async Task<CleanupResult> SearchAsync(CleanupOptions options, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now.AddDays(-options.Days);
        var result = new CleanupResult();
        var areas = new List<(string Name, Func<Task<IEnumerable<CleanupItem>>> Read)>();
        if (options.InactiveUsers)
        {
            areas.Add(("Users", async () => InactiveUsers(await _graph.GetAllAsync(UsersUrl, ct), cutoff, options.Days)));
        }
        if (options.EntraDevices)
        {
            areas.Add(("Entra devices", async () => InactiveEntraDevices(await _graph.GetAllAsync(DevicesUrl, ct), cutoff, options.Days)));
        }
        if (options.IntuneDevices)
        {
            areas.Add(("Intune devices", async () => InactiveIntuneDevices(await _graph.GetAllAsync(ManagedDevicesUrl, ct), cutoff, options.Days)));
        }
        if (options.EmptyGroups)
        {
            areas.Add(("Groups", async () => EmptyGroups(await _graph.GetAllAsync(GroupsUrl, ct))));
        }

        foreach (var (name, read) in areas)
        {
            try
            {
                result.Items.AddRange(await read());
            }
            catch (Exception ex) when (!ct.IsCancellationRequested
                && ex is HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException)
            {
                // One unreadable area must not hide the others, but it has to be reported.
                result.Failures.Add($"{name}: {ex.Message}");
            }
        }

        return result;
    }

    private static IEnumerable<CleanupItem> InactiveUsers(List<JsonElement> users, DateTimeOffset cutoff, int days)
    {
        foreach (var user in users)
        {
            var activity = user.TryGetProperty("signInActivity", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
            var last = Latest(
                Date(activity, "lastSignInDateTime"),
                Date(activity, "lastNonInteractiveSignInDateTime"),
                Date(activity, "lastSuccessfulSignInDateTime"));
            var created = Date(user, "createdDateTime");

            // A user who never signed in counts only once the account is older than the period.
            if (IsInactive(last, created, cutoff))
            {
                yield return new CleanupItem
                {
                    Type = string.Equals(GraphReader.GetString(user, "userType"), "Guest", StringComparison.OrdinalIgnoreCase) ? "Guest" : "User",
                    Name = GraphReader.GetString(user, "displayName") ?? "(no name)",
                    Details = Join(GraphReader.GetString(user, "userPrincipalName"), Synced(user)),
                    LastActivity = Format(last),
                    Created = Format(created, string.Empty),
                    Reason = last is null ? "Never signed in" : $"No sign-in for {days} days",
                    Status = Enabled(user),
                    ObjectId = GraphReader.GetString(user, "id") ?? string.Empty
                };
            }
        }
    }

    private static IEnumerable<CleanupItem> InactiveEntraDevices(List<JsonElement> devices, DateTimeOffset cutoff, int days)
    {
        foreach (var device in devices)
        {
            var last = Date(device, "approximateLastSignInDateTime");
            var registered = Date(device, "registrationDateTime");
            if (IsInactive(last, registered, cutoff))
            {
                yield return new CleanupItem
                {
                    Type = "Entra device",
                    Name = GraphReader.GetString(device, "displayName") ?? "(no name)",
                    Details = Join(
                        OsAndVersion(device, "operatingSystem", "operatingSystemVersion"),
                        JoinType(GraphReader.GetString(device, "trustType")),
                        Synced(device)),
                    LastActivity = Format(last),
                    Created = Format(registered, string.Empty),
                    Reason = last is null ? "Never signed in" : $"No sign-in for {days} days",
                    Status = Enabled(device),
                    ObjectId = GraphReader.GetString(device, "id") ?? string.Empty
                };
            }
        }
    }

    private static IEnumerable<CleanupItem> InactiveIntuneDevices(List<JsonElement> devices, DateTimeOffset cutoff, int days)
    {
        foreach (var device in devices)
        {
            var last = Date(device, "lastSyncDateTime");
            var enrolled = Date(device, "enrolledDateTime");
            if (IsInactive(last, enrolled, cutoff))
            {
                yield return new CleanupItem
                {
                    Type = "Intune device",
                    Name = GraphReader.GetString(device, "deviceName") ?? "(no name)",
                    Details = Join(
                        OsAndVersion(device, "operatingSystem", "osVersion"),
                        GraphReader.GetString(device, "userPrincipalName")),
                    LastActivity = Format(last),
                    Created = Format(enrolled, string.Empty),
                    Reason = last is null ? "Never checked in" : $"No check-in for {days} days",
                    Status = HasPrimaryUser(device) ? "Primary user assigned" : "No primary user",
                    ObjectId = GraphReader.GetString(device, "id") ?? string.Empty
                };
            }
        }
    }

    private static IEnumerable<CleanupItem> EmptyGroups(List<JsonElement> groups)
    {
        foreach (var group in groups)
        {
            // Without the members list it cannot be told whether the group is empty, so it is not listed.
            if (group.TryGetProperty("members", out var members) && members.ValueKind == JsonValueKind.Array && members.GetArrayLength() == 0)
            {
                yield return new CleanupItem
                {
                    Type = "Group",
                    Name = GraphReader.GetString(group, "displayName") ?? "(no name)",
                    Details = Join(GroupType(group), Synced(group)),
                    // Groups have no activity date.
                    LastActivity = NotApplicable,
                    Created = Format(Date(group, "createdDateTime"), string.Empty),
                    Reason = "No members",
                    Status = NotApplicable,
                    ObjectId = GraphReader.GetString(group, "id") ?? string.Empty
                };
            }
        }
    }

    /// <summary>Intune stores the primary user as the device's user; a shared or userless device has none.</summary>
    private static bool HasPrimaryUser(JsonElement device) =>
        !string.IsNullOrEmpty(GraphReader.GetString(device, "userId")) || !string.IsNullOrEmpty(GraphReader.GetString(device, "userPrincipalName"));

    private static bool IsInactive(DateTimeOffset? last, DateTimeOffset? created, DateTimeOffset cutoff) =>
        last is { } seen ? seen < cutoff : created is null || created < cutoff;

    private static string GroupType(JsonElement group)
    {
        var types = group.TryGetProperty("groupTypes", out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList()
            : new List<string>();
        var mail = group.TryGetProperty("mailEnabled", out var m) && m.ValueKind == JsonValueKind.True;
        var security = group.TryGetProperty("securityEnabled", out var s) && s.ValueKind == JsonValueKind.True;

        var kind = types.Contains("Unified", StringComparer.OrdinalIgnoreCase) ? "Microsoft 365"
            : security && mail ? "Mail-enabled security"
            : security ? "Security"
            : mail ? "Distribution list"
            : "Group";
        return types.Contains("DynamicMembership", StringComparer.OrdinalIgnoreCase) ? kind + ", dynamic" : kind;
    }

    private static string JoinType(string? trustType) => trustType switch
    {
        "AzureAd" => "Entra joined",
        "ServerAd" => "Hybrid joined",
        "Workplace" => "Entra registered",
        _ => string.Empty
    };

    private static string Synced(JsonElement item) =>
        item.TryGetProperty("onPremisesSyncEnabled", out var p) && p.ValueKind == JsonValueKind.True ? "synced from on-premises" : string.Empty;

    private static string Enabled(JsonElement item) =>
        !item.TryGetProperty("accountEnabled", out var p) ? NotApplicable
        : p.ValueKind == JsonValueKind.True ? "Enabled"
        : p.ValueKind == JsonValueKind.False ? "Disabled"
        : NotApplicable;

    /// <summary>The parts that have a value, separated by a middle dot.</summary>
    private static string Join(params string?[] parts) =>
        string.Join(" · ", parts.Where(x => !string.IsNullOrWhiteSpace(x)));

    /// <summary>An operating system and its version, such as "Windows 10.0.26100".</summary>
    private static string OsAndVersion(JsonElement item, string name, string version) =>
        string.Join(" ", new[] { GraphReader.GetString(item, name), GraphReader.GetString(item, version) }.Where(x => !string.IsNullOrWhiteSpace(x)));

    /// <summary>A date from Graph, or null when it is missing or the placeholder Intune uses for "never".</summary>
    private static DateTimeOffset? Date(JsonElement item, string name) =>
        GraphReader.GetString(item, name) is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
        && date.Year > 1601
            ? date
            : null;

    /// <summary>The latest of the dates that are known, or null when none is.</summary>
    private static DateTimeOffset? Latest(params DateTimeOffset?[] dates) => dates.Max();

    private static string Format(DateTimeOffset? date, string missing = Never) =>
        date is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : missing;
}
