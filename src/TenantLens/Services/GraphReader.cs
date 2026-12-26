using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TenantLens.Services;

/// <summary>
/// Reads a Microsoft API (Microsoft Graph by default) with GET requests only. Follows next-page links, but only on the
/// same host over HTTPS, because every request carries the access token, and retries requests that are throttled.
/// </summary>
internal sealed class GraphReader
{
    public const string GraphHost = "graph.microsoft.com";
    // Intune can throttle for half a minute or more, so the waits grow to 32 seconds: about a minute in all.
    private const int MaxRetries = 5;

    private readonly Func<Task<string>> _getToken;
    private readonly HttpClient _http;
    private readonly string _host;

    /// <param name="host">The only host requests may go to, such as api.securitycenter.microsoft.com.</param>
    public GraphReader(Func<Task<string>> getToken, HttpClient http, string host = GraphHost)
    {
        _getToken = getToken;
        _http = http;
        _host = host;
    }

    /// <summary>The items of every page of a collection.</summary>
    public async Task<List<JsonElement>> GetAllAsync(string url, CancellationToken ct, bool eventual = false)
    {
        var items = new List<JsonElement>();
        string? next = url;
        while (next is not null)
        {
            using var page = await GetAsync(next, ct, eventual);
            if (page.RootElement.TryGetProperty("value", out var values) && values.ValueKind == JsonValueKind.Array)
            {
                items.AddRange(values.EnumerateArray().Select(v => v.Clone()));
            }

            next = GetString(page.RootElement, "@odata.nextLink");
        }

        return items;
    }

    /// <param name="eventual">Adds the ConsistencyLevel header, which $search and $count on directory objects require.</param>
    public async Task<JsonDocument> GetAsync(string url, CancellationToken ct, bool eventual = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, _host, StringComparison.OrdinalIgnoreCase))
        {
            throw new HttpRequestException("The server returned a link to another host.");
        }

        for (var attempt = 0; ; attempt++)
        {
            // After cancelling, send nothing more. HttpClient leaves this check to its handler.
            ct.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _getToken());
            if (eventual)
            {
                request.Headers.Add("ConsistencyLevel", "eventual");
            }
            if (_host == GraphHost)
            {
                // The BitLocker key and LAPS APIs refuse requests that do not name the client.
                request.Headers.Add("ocp-client-name", "Tenant Lens");
                request.Headers.Add("ocp-client-version", "1.0");
            }
            using var response = await _http.SendAsync(request, ct);

            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
                && attempt < MaxRetries)
            {
                await Task.Delay(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt + 1)), ct);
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
            message = Inner(message);
            return message is null ? string.Empty : message.Length > 200 ? message[..200] + "…" : message;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Intune puts its own error, as JSON, inside the message. Its "Message" is the readable part; the operation and
    /// activity IDs after it are only for Microsoft support.
    /// </summary>
    private static string? Inner(string? message)
    {
        if (message is null || !message.TrimStart().StartsWith('{'))
        {
            return message;
        }

        try
        {
            using var inner = JsonDocument.Parse(message);
            var text = GetString(inner.RootElement, "Message") ?? message;
            var ids = text.IndexOf(" - Operation ID", StringComparison.Ordinal);
            return ids > 0 ? text[..ids] : text;
        }
        catch (JsonException)
        {
            return message;
        }
    }

    public static string? GetString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}
