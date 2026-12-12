using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;

namespace TenantLens.Services;

public sealed record EntraGroup(string Id, string DisplayName);

public sealed class IntuneSearchResult
{
    /// <summary>Groups whose name is exactly the one searched for. Names are not unique in Entra ID.</summary>
    public List<EntraGroup> Groups { get; } = new();

    /// <summary>Similar group names, filled only when no group matches.</summary>
    public List<string> Suggestions { get; } = new();

    /// <summary>
    /// True when no name matched exactly, but the groups found differ from the search text only in spaces,
    /// dash characters or letter case.
    /// </summary>
    public bool NameDiffers { get; set; }

    public List<IntuneAssignmentItem> Items { get; } = new();

    /// <summary>Intune areas that could not be read, so the result may be incomplete.</summary>
    public List<string> Failures { get; } = new();
}

/// <summary>Finds the Intune objects that are directly assigned to an Entra ID group.</summary>
public sealed class IntuneAssignmentService
{
    // Many Intune object types (settings catalog, scripts, update profiles) exist only in beta.
    private const string Base = "https://graph.microsoft.com/beta/";
    private const string GraphHost = "graph.microsoft.com";
    private const int MaxParallel = 4;
    private const int MaxRetries = 4;

    private static readonly HttpClient SharedHttp = new();

    private sealed record Area(string Category, string Path, string NameProperty = "displayName");

    private static readonly Area[] Areas =
    {
        new("App", "deviceAppManagement/mobileApps"),
        new("App configuration (devices)", "deviceAppManagement/mobileAppConfigurations"),
        new("App configuration (apps)", "deviceAppManagement/targetedManagedAppConfigurations"),
        new("App protection (iOS)", "deviceAppManagement/iosManagedAppProtections"),
        new("App protection (Android)", "deviceAppManagement/androidManagedAppProtections"),
        new("App protection (Windows)", "deviceAppManagement/windowsManagedAppProtections"),
        new("iOS provisioning profile", "deviceAppManagement/iosLobAppProvisioningConfigurations"),
        new("eBook", "deviceAppManagement/managedEBooks"),
        new("Policy set", "deviceAppManagement/policySets"),
        new("Configuration profile", "deviceManagement/deviceConfigurations"),
        new("Settings catalog / security", "deviceManagement/configurationPolicies", "name"),
        new("Administrative template", "deviceManagement/groupPolicyConfigurations"),
        new("Endpoint security (legacy)", "deviceManagement/intents"),
        new("BIOS configuration", "deviceManagement/hardwareConfigurations"),
        new("Compliance policy", "deviceManagement/deviceCompliancePolicies"),
        new("Compliance policy (Linux)", "deviceManagement/compliancePolicies", "name"),
        new("PowerShell script", "deviceManagement/deviceManagementScripts"),
        new("Remediation", "deviceManagement/deviceHealthScripts"),
        new("Shell script", "deviceManagement/deviceShellScripts"),
        new("macOS custom attribute", "deviceManagement/deviceCustomAttributeShellScripts"),
        new("Feature update", "deviceManagement/windowsFeatureUpdateProfiles"),
        new("Quality update (expedite)", "deviceManagement/windowsQualityUpdateProfiles"),
        new("Quality update policy", "deviceManagement/windowsQualityUpdatePolicies"),
        new("Driver update", "deviceManagement/windowsDriverUpdateProfiles"),
        new("Autopilot profile", "deviceManagement/windowsAutopilotDeploymentProfiles"),
        new("Enrollment configuration", "deviceManagement/deviceEnrollmentConfigurations"),
        new("Apple enrollment profile", "deviceManagement/appleUserInitiatedEnrollmentProfiles"),
        new("Terms and conditions", "deviceManagement/termsAndConditions"),
        new("Company Portal branding", "deviceManagement/intuneBrandingProfiles", "profileName")
    };

    private readonly Func<Task<string>> _getToken;
    private readonly HttpClient _http;

    public IntuneAssignmentService(Func<Task<string>> getToken, HttpClient? http = null)
    {
        _getToken = getToken;
        _http = http ?? SharedHttp;
    }

    public async Task<IntuneSearchResult> SearchAsync(string groupName, CancellationToken ct = default)
    {
        var token = await _getToken();
        var result = new IntuneSearchResult();
        var name = groupName.Trim().Replace("'", "''");

        // An object ID finds the group itself.
        if (InputText.IsObjectId(groupName.Trim(), out var id))
        {
            try
            {
                using var group = await GetAsync($"{Base}groups/{id}?$select=id,displayName", token, ct);
                result.Groups.Add(new EntraGroup(id, GetString(group.RootElement, "displayName") ?? id));
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return result;
            }
        }

        var matches = result.Groups.Count > 0
            ? new List<JsonElement>()
            : await GetAllAsync(GroupUrl($"displayName eq '{name}'"), token, ct);
        result.Groups.AddRange(matches.Select(g => new EntraGroup(GetString(g, "id")!, GetString(g, "displayName") ?? groupName)));
        if (result.Groups.Count == 0 && !InputText.IsObjectId(groupName.Trim(), out _))
        {
            // Names copied from documents often differ invisibly: a trailing space, or an en dash instead of a hyphen.
            var similar = await FindSimilarGroupsAsync(groupName.Trim(), token, ct);
            var key = NormalizeName(groupName);
            result.Groups.AddRange(similar.Where(g => NormalizeName(g.DisplayName) == key));
            if (result.Groups.Count == 0)
            {
                result.Suggestions.AddRange(similar.Select(g => g.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).Take(5));
                return result;
            }

            result.NameDiffers = true;
        }

        var groups = result.Groups.ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(MaxParallel);
        var outcomes = await Task.WhenAll(Areas.Select(async area =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return (Items: await SearchAreaAsync(area, groups, token, ct), Failure: (string?)null);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested
                && ex is HttpRequestException or JsonException or TaskCanceledException)
            {
                // One unreadable area must not hide the others, but it has to be reported.
                return (Items: new List<IntuneAssignmentItem>(), Failure: $"{area.Category}: {ex.Message}");
            }
            finally
            {
                gate.Release();
            }
        }));

        result.Items.AddRange(outcomes.SelectMany(o => o.Items)
            .OrderBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase));
        result.Failures.AddRange(outcomes.Select(o => o.Failure).OfType<string>());
        return result;
    }

    private async Task<List<IntuneAssignmentItem>> SearchAreaAsync(
        Area area, Dictionary<string, EntraGroup> groups, string token, CancellationToken ct)
    {
        List<JsonElement> objects;
        var expanded = true;
        try
        {
            objects = await GetAllAsync(Base + area.Path + "?$expand=assignments", token, ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest
            or HttpStatusCode.InternalServerError or HttpStatusCode.NotImplemented)
        {
            // Some Intune collections do not support $expand; read assignments per object instead.
            expanded = false;
            objects = await GetAllAsync(Base + area.Path, token, ct);
        }

        var items = new List<IntuneAssignmentItem>();
        foreach (var obj in objects)
        {
            List<JsonElement> assignments;
            if (expanded && obj.TryGetProperty("assignments", out var inline) && inline.ValueKind == JsonValueKind.Array)
            {
                assignments = inline.EnumerateArray().ToList();
                if (GetString(obj, "assignments@odata.nextLink") is { } next)
                {
                    assignments.AddRange(await GetAllAsync(next, token, ct));
                }
            }
            else
            {
                var id = Uri.EscapeDataString(GetString(obj, "id") ?? string.Empty);
                assignments = await GetAllAsync($"{Base}{area.Path}/{id}/assignments", token, ct);
            }

            foreach (var assignment in assignments)
            {
                if (!assignment.TryGetProperty("target", out var target) || target.ValueKind != JsonValueKind.Object
                    || GetString(target, "groupId") is not { } groupId || !groups.TryGetValue(groupId, out var group))
                {
                    continue;
                }

                items.Add(new IntuneAssignmentItem
                {
                    Category = area.Category,
                    Name = GetString(obj, area.NameProperty) ?? "(no name)",
                    ObjectId = GetString(obj, "id") ?? string.Empty,
                    Assignment = Describe(assignment, target, isApp: area.Path == "deviceAppManagement/mobileApps"),
                    GroupName = group.DisplayName,
                    GroupId = group.Id
                });
            }
        }

        return items;
    }

    private static string Describe(JsonElement assignment, JsonElement target, bool isApp)
    {
        var excluded = GetString(target, "@odata.type")?.EndsWith("exclusionGroupAssignmentTarget", StringComparison.OrdinalIgnoreCase) == true;
        var text = excluded ? "Excluded" : "Included";

        if (isApp && GetString(assignment, "intent") is { } intent)
        {
            text += " · " + intent switch
            {
                "required" => "Required",
                "available" => "Available",
                "uninstall" => "Uninstall",
                "availableWithoutEnrollment" => "Available without enrollment",
                _ => intent
            };
        }

        return GetString(target, "deviceAndAppManagementAssignmentFilterType") switch
        {
            "include" => text + " · include filter",
            "exclude" => text + " · exclude filter",
            _ => text
        };
    }

    /// <summary>Groups whose names start with the text, or contain its words (Graph search), without repeats.</summary>
    private async Task<List<EntraGroup>> FindSimilarGroupsAsync(string text, string token, CancellationToken ct)
    {
        var found = new List<JsonElement>();
        using (var starting = await GetAsync(GroupUrl($"startswith(displayName,'{text.Replace("'", "''")}')") + "&$top=10", token, ct))
        {
            found.AddRange(starting.RootElement.GetProperty("value").EnumerateArray().Select(g => g.Clone()));
        }

        // $search matches whole words, so it also finds names whose dashes or spaces differ.
        var words = new string(text.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Trim();
        if (words.Length > 0)
        {
            try
            {
                var search = Uri.EscapeDataString($"\"displayName:{words}\"");
                using var searched = await GetAsync($"{Base}groups?$search={search}&$select=id,displayName&$top=25", token, ct, eventual: true);
                found.AddRange(searched.RootElement.GetProperty("value").EnumerateArray().Select(g => g.Clone()));
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest)
            {
                // Search is only a fallback for suggestions.
            }
        }

        return found
            .Select(g => new EntraGroup(GetString(g, "id") ?? string.Empty, GetString(g, "displayName") ?? string.Empty))
            .Where(g => g.Id.Length > 0)
            .DistinctBy(g => g.Id)
            .ToList();
    }

    /// <summary>A group name without letter case, spaces or differences between dash characters.</summary>
    internal static string NormalizeName(string name)
    {
        var text = new System.Text.StringBuilder(name.Length);
        foreach (var c in name.Normalize(System.Text.NormalizationForm.FormKC))
        {
            if (char.IsWhiteSpace(c) || c is '\u200B' or '\u200C' or '\u200D' or '\uFEFF')
            {
                continue;
            }

            text.Append(char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.DashPunctuation || c == '\u2212'
                ? '-'
                : char.ToLowerInvariant(c));
        }

        return text.ToString();
    }

    private static string GroupUrl(string filter) =>
        $"{Base}groups?$filter={Uri.EscapeDataString(filter)}&$select=id,displayName";

    private async Task<List<JsonElement>> GetAllAsync(string url, string token, CancellationToken ct)
    {
        var items = new List<JsonElement>();
        string? next = url;
        while (next is not null)
        {
            using var page = await GetAsync(next, token, ct);
            if (page.RootElement.TryGetProperty("value", out var values))
            {
                items.AddRange(values.EnumerateArray().Select(v => v.Clone()));
            }

            next = GetString(page.RootElement, "@odata.nextLink");
        }

        return items;
    }

    private async Task<JsonDocument> GetAsync(string url, string token, CancellationToken ct, bool eventual = false)
    {
        // The request carries the access token, so every URL, next-page links included, must be HTTPS on Microsoft Graph.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, GraphHost, StringComparison.OrdinalIgnoreCase))
        {
            throw new HttpRequestException("The server returned a link to another host.");
        }

        for (var attempt = 0; ; attempt++)
        {
            // After cancelling, send nothing more. HttpClient leaves this check to its handler.
            ct.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (eventual)
            {
                // Required for $search on directory objects.
                request.Headers.Add("ConsistencyLevel", "eventual");
            }
            using var response = await _http.SendAsync(request, ct);

            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
                && attempt < MaxRetries)
            {
                await Task.Delay(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"{(int)response.StatusCode} {ErrorMessage(body)}".Trim(), null, response.StatusCode);
            }

            return JsonDocument.Parse(body);
        }
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var message = document.RootElement.TryGetProperty("error", out var error) ? GetString(error, "message") : null;
            return message is null ? string.Empty : message.Length > 200 ? message[..200] + "…" : message;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string? GetString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}
