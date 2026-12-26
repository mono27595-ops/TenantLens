using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;

namespace TenantLens.Services;

public sealed class GraphSearchService
{
    private static readonly HttpClient SharedHttp = new();
    private const string Base = "https://graph.microsoft.com/v1.0";

    private readonly GraphReader _graph;

    /// <param name="getToken">Returns a Microsoft Graph access token.</param>
    /// <param name="http">The client for the requests; the shared one when null. Tests pass one with a fake handler.</param>
    public GraphSearchService(Func<Task<string>> getToken, HttpClient? http = null)
    {
        _graph = new GraphReader(getToken, http ?? SharedHttp);
    }

    public async Task<List<SearchResultItem>> SearchAsync(string email, CancellationToken ct = default)
    {
        var raw = email.Trim();
        var sink = new Dictionary<string, SearchResultItem>(StringComparer.OrdinalIgnoreCase);

        const string UserSelect = "id,displayName,userPrincipalName,mail,proxyAddresses,otherMails,accountEnabled";
        const string GroupSelect = "id,displayName,mail,proxyAddresses";

        var e = ODataEscape(raw);
        var smtpLower = ODataEscape("smtp:" + raw.ToLowerInvariant());
        var smtpUpper = ODataEscape("SMTP:" + raw.ToLowerInvariant());
        var proxies = $"proxyAddresses/any(p:p eq '{smtpLower}') or proxyAddresses/any(p:p eq '{smtpUpper}')";

        await QueryAsync(Url("users", $"mail eq '{e}' or userPrincipalName eq '{e}'", UserSelect, count: false), "User", raw, useConsistency: false, sink, ct);
        await QueryAsync(Url("users", proxies, UserSelect, count: true), "User", raw, useConsistency: true, sink, ct);
        await QueryAsync(Url("users", $"otherMails/any(m:m eq '{e}')", UserSelect, count: true), "User", raw, useConsistency: true, sink, ct);
        await QueryAsync(Url("groups", $"mail eq '{e}'", GroupSelect, count: false), "Group", raw, useConsistency: false, sink, ct);
        await QueryAsync(Url("groups", proxies, GroupSelect, count: true), "Group", raw, useConsistency: true, sink, ct);

        return sink.Values.OrderBy(r => r.ObjectType).ThenBy(r => r.DisplayName).ToList();
    }

    /// <summary>
    /// A query URL. The filter is URL-encoded, so characters such as &amp; or # in the searched text stay part of
    /// the filter value and cannot add query options. Quotes are already doubled by ODataEscape.
    /// </summary>
    private static string Url(string collection, string filter, string select, bool count) =>
        $"{collection}?{(count ? "$count=true&" : string.Empty)}$filter={Uri.EscapeDataString(filter)}&$select={select}&$top=50";

    private async Task QueryAsync(
        string path,
        string objectType,
        string email,
        bool useConsistency,
        Dictionary<string, SearchResultItem> sink,
        CancellationToken ct)
    {
        // GraphReader checks for Stop before each request, retries when throttled and keeps requests on Graph.
        using var document = await _graph.GetAsync(Base + "/" + path, ct, eventual: useConsistency);
        if (!document.RootElement.TryGetProperty("value", out var values))
        {
            return;
        }

        foreach (var item in values.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String
                ? idProp.GetString() ?? string.Empty
                : Guid.NewGuid().ToString();

            var key = objectType + ":" + id;

            var displayName = GetString(item, "displayName") ?? "(no display name)";
            var userPrincipalName = GetString(item, "userPrincipalName");
            var mail = GetString(item, "mail");
            var account = userPrincipalName ?? mail ?? string.Empty;

            var match = DetermineMatch(email, item, objectType);

            if (sink.TryGetValue(key, out var existing))
            {
                if (IsPrimary(match) && !IsPrimary(existing.MatchedProperty))
                {
                    existing.MatchedProperty = match;
                }
                else if (!IsPrimary(match) && !IsPrimary(existing.MatchedProperty) && !existing.MatchedProperty.Contains(match))
                {
                    existing.MatchedProperty += ", " + match;
                }
            }
            else
            {
                sink[key] = new SearchResultItem
                {
                    ObjectType = objectType,
                    DisplayName = displayName,
                    Account = account,
                    ObjectId = id,
                    MatchedProperty = match
                };
            }
        }
    }

    private static string DetermineMatch(string email, JsonElement item, string objectType)
    {
        var mail = GetString(item, "mail");
        if (mail is not null && string.Equals(mail, email, StringComparison.OrdinalIgnoreCase))
        {
            return objectType == "Group" ? "Primary (group mail)" : "Primary mail";
        }

        var upn = GetString(item, "userPrincipalName");
        if (upn is not null && string.Equals(upn, email, StringComparison.OrdinalIgnoreCase))
        {
            return "Primary UPN";
        }

        var hasPrimaryProxy = false;
        var hasAliasProxy = false;
        if (item.TryGetProperty("proxyAddresses", out var proxies) && proxies.ValueKind == JsonValueKind.Array)
        {
            foreach (var proxy in proxies.EnumerateArray())
            {
                if (proxy.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var value = proxy.GetString() ?? string.Empty;
                var colon = value.IndexOf(':');
                if (colon < 0)
                {
                    continue;
                }

                var prefix = value.Substring(0, colon);
                var address = value.Substring(colon + 1);
                if (!string.Equals(address, email, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (prefix == "SMTP")
                {
                    hasPrimaryProxy = true;
                }
                else if (prefix.Equals("smtp", StringComparison.OrdinalIgnoreCase))
                {
                    hasAliasProxy = true;
                }
            }
        }

        var hasOtherMail = false;
        if (item.TryGetProperty("otherMails", out var others) && others.ValueKind == JsonValueKind.Array)
        {
            foreach (var other in others.EnumerateArray())
            {
                if (other.ValueKind == JsonValueKind.String && string.Equals(other.GetString(), email, StringComparison.OrdinalIgnoreCase))
                {
                    hasOtherMail = true;
                    break;
                }
            }
        }

        if (hasPrimaryProxy)
        {
            return "Primary (proxy SMTP)";
        }
        if (hasAliasProxy)
        {
            return "Alias (proxy smtp)";
        }
        if (hasOtherMail)
        {
            return "Alias (otherMails)";
        }

        return "Matched";
    }

    private static bool IsPrimary(string match) => match.StartsWith("Primary", StringComparison.OrdinalIgnoreCase);

    private static string? GetString(JsonElement item, string name)
    {
        if (item.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }

    private static string ODataEscape(string value) => value.Replace("'", "''");
}
