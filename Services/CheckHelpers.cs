using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TenantLens.Services;

/// <summary>Shared by the tenant check and the user checker: running one check, and reading API answers.</summary>
internal static class CheckHelpers
{
    /// <summary>
    /// Runs one check. A missing permission or licence, a feature that is not set up, or an unexpected answer gives n/a
    /// with the reason, so one check can never stop the others.
    /// </summary>
    public static async Task<HealthOutcome> RunCheckAsync(Func<Task<HealthOutcome>> run, string needs, CancellationToken ct)
    {
        try
        {
            return await run();
        }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested
            && ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            && ex.Message.Contains("service principal for App ID", StringComparison.OrdinalIgnoreCase))
        {
            // Some Microsoft APIs, such as message trace, work only after a service principal for one of Microsoft's
            // apps is created in the tenant; the permission alone is not enough.
            return HealthOutcome.NotApplicable($"Not set up in this tenant: an admin must first create the service principal for the Microsoft app this check uses. See the setup guide. ({ex.Message})");
        }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested && ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return HealthOutcome.NotApplicable("Not checked: Microsoft asked Tenant Lens to slow down (throttling) and was still busy after a minute of retries. Run the check again in a few minutes.");
        }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested
            && ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // Microsoft answers 403 both for a missing permission and a missing licence; its message tells them apart.
            return IsLicence(ex.Message)
                ? HealthOutcome.NotApplicable("Not licensed: the tenant does not have the licence this check needs. If it does not use that product, turn it off in Settings.")
                : HealthOutcome.NotApplicable($"Missing permission: {needs}. Add it to the app registration, grant admin consent, then reconnect.");
        }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested && ex.StatusCode == HttpStatusCode.NotFound)
        {
            return HealthOutcome.NotApplicable("Not configured in this tenant.");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            // An unexpected answer must not hide the other checks; it is shown so it can be looked into.
            return HealthOutcome.NotApplicable("Could not be checked: " + ex.Message);
        }
    }

    /// <summary>Tenants that publish Microsoft's own apps; their apps are not "unverified".</summary>
    public static readonly IReadOnlySet<string> MicrosoftTenants = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "f8cdef31-a31e-4b4a-93e4-5f571e91255a",
        "72f988bf-86f1-41af-91ab-2d7cd011db47",
    };

    public const string GlobalAdministrator = "62e90394-69f5-4237-9190-012177145e10";

    /// <summary>Built-in roles that can take over the tenant or much of it, by role template ID.</summary>
    public static readonly IReadOnlyDictionary<string, string> PrivilegedRoles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [GlobalAdministrator] = "Global Administrator",
        ["e8611ab8-c189-46e8-94e1-60213ab1f814"] = "Privileged Role Administrator",
        ["7be44c8a-adaf-4e2a-84d6-ab2649e08a13"] = "Privileged Authentication Administrator",
        ["194ae4cb-b126-40b2-bd5b-6091b380977d"] = "Security Administrator",
        ["9b895d92-2cd3-44c7-9d02-a6ac2d5ea5c3"] = "Application Administrator",
        ["158c047a-c907-4556-b7ef-446551a6b5f7"] = "Cloud Application Administrator",
        ["b1be1c3e-b65d-4f19-8427-f6fa0d97feb9"] = "Conditional Access Administrator",
        ["29232cdf-9323-42fd-ade2-1d097af3e4de"] = "Exchange Administrator",
        ["f28a1f50-f6e7-4571-818b-6a12f2af6b6c"] = "SharePoint Administrator",
        ["fe930be7-5e62-47db-91af-98c3a49a38b1"] = "User Administrator",
        ["3a2c62db-5318-420d-8d74-23affee5d9d5"] = "Intune Administrator",
        ["c4e39bd9-1100-46d3-8c65-fb160da0071f"] = "Authentication Administrator",
        ["729827e3-9c14-49f7-bb1b-9608f156bbb8"] = "Helpdesk Administrator",
        ["8ac3fc64-6eca-42ea-9e69-59f4c7b60eb2"] = "Hybrid Identity Administrator",
    };

    /// <summary>True when a refusal is about a missing licence rather than a missing permission.</summary>
    public static bool IsLicence(string message) =>
        new[] { "licen", "SKU", "premium", "AadPremium" }.Any(word => message.Contains(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>Calls a read that may fail because a licence or feature is missing; such a failure gives null.</summary>
    public static async Task<T?> Optional<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads an object that may not exist, such as the risk record of a user who was never at risk: only "not found"
    /// gives null. A refusal is passed on, so a missing permission or licence shows as n/a and never as a pass.
    /// </summary>
    public static async Task<T?> IfExists<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public static string? Text(JsonElement item, string name) => GraphReader.GetString(item, name);

    public static JsonElement? Child(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    public static bool Flag(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public static long Number(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;

    /// <summary>A number that may have decimals, such as Secure Score points; 0 when missing.</summary>
    public static double Real(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;

    public static List<string> Strings(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList()
            : new List<string>();

    public static List<JsonElement> Array(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToList()
            : new List<JsonElement>();

    public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A date from the API, or null when it is missing or a placeholder for "never".</summary>
    public static DateTimeOffset? Date(JsonElement item, string name) =>
        Text(item, name) is { } text
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
        && date.Year > 1601
            ? date
            : null;

    public static string Day(DateTimeOffset date) => date.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Up to five names, then how many more, so a long list stays readable.</summary>
    public static string Names(IEnumerable<string> names)
    {
        var list = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return list.Count <= 5 ? string.Join(", ", list) : string.Join(", ", list.Take(5)) + $" and {list.Count - 5:N0} more";
    }

    public static string Count(int count, string singular, string? plural = null) =>
        $"{count:N0} {(count == 1 ? singular : plural ?? singular + "s")}";

    /// <summary>The share of its storage limit a OneDrive may use before the User checker reports it.</summary>
    public const double StorageWarningShare = 0.9;

    /// <summary>The share above as messages show it, the same on every PC: "90%".</summary>
    public static string StorageWarningPercent { get; } = $"{(int)Math.Round(StorageWarningShare * 100)}%";

    /// <summary>
    /// The storage a drive uses and its limit, from its Graph quota, or null when Graph gives no limit.
    /// </summary>
    public static (long Used, long Total)? Quota(JsonElement drive) =>
        Child(drive, "quota") is { } quota && Number(quota, "total") is > 0 and var total ? (Number(quota, "used"), total) : null;

    /// <summary>True for a OneDrive: OneDrives live on the tenant's "-my" SharePoint host, other sites do not.</summary>
    public static bool IsOneDrive(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.EndsWith("-my.sharepoint.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>A size in bytes as people read it, such as 912 MB or 1.4 TB.</summary>
    public static string Size(long bytes)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB", "PB" };
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? bytes.ToString("N0", CultureInfo.InvariantCulture) + " bytes" : value.ToString(value < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>Used storage as a whole percentage of the limit, rounded down so 89.9% does not show as 90%.</summary>
    public static int Percent(long used, long total) => (int)Math.Floor(used * 100.0 / total);
}
