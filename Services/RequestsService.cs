using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

/// <summary>Which kinds of user requests to list, and how many days back. Pending ones are listed whatever their age.</summary>
public sealed record RequestOptions(bool AppConsent, bool ReportedEmails, bool AccessPackages, int Days = 30);

public sealed class RequestsResult
{
    public List<RequestItem> Items { get; } = new();

    /// <summary>Sources that could not be read, with the reason, so the result may be incomplete.</summary>
    public List<string> Failures { get; } = new();
}

/// <summary>
/// Lists what users asked admins for: app consent requests, emails reported as phishing or junk, and access package
/// requests. It only reads them; nothing is approved, denied or reviewed.
/// </summary>
public sealed class RequestsService
{
    private const string Graph = "https://graph.microsoft.com/v1.0/";
    private const string Beta = "https://graph.microsoft.com/beta/";
    private const string ConsentRequests = Graph + "identityGovernance/appConsent/appConsentRequests";
    private const string AccessRequests = Graph + "identityGovernance/entitlementManagement/assignmentRequests?$expand=requestor,accessPackage";

    // The emailThreatSubmission API exists only in beta.
    private const string ReportedEmails = Beta + "security/threatSubmission/emailThreats";

    private static readonly HttpClient SharedHttp = new();

    private readonly GraphReader _graph;

    public RequestsService(Func<Task<string>> getToken, HttpClient? http = null)
    {
        _graph = new GraphReader(getToken, http ?? SharedHttp);
    }

    /// <param name="now">The current time; requests made before now minus the option's days are left out unless pending.</param>
    public async Task<RequestsResult> SearchAsync(RequestOptions options, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now.AddDays(-options.Days);
        var result = new RequestsResult();
        var sources = new List<(string Name, string Permission, Func<Task<IEnumerable<RequestItem>>> Read)>();
        if (options.AppConsent)
        {
            sources.Add(("App consent requests", "ConsentRequest.Read.All", () => AppConsentAsync(cutoff, ct)));
        }
        if (options.ReportedEmails)
        {
            sources.Add(("Reported emails", "ThreatSubmission.Read.All", () => ReportedEmailsAsync(cutoff, ct)));
        }
        if (options.AccessPackages)
        {
            sources.Add(("Access package requests", "EntitlementManagement.Read.All", () => AccessPackagesAsync(cutoff, ct)));
        }

        foreach (var (name, permission, read) in sources)
        {
            try
            {
                result.Items.AddRange(await read());
            }
            catch (HttpRequestException ex) when (!ct.IsCancellationRequested && ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                result.Failures.Add(IsLicence(ex.Message)
                    ? $"{name}: Not licensed: the tenant does not have the licence this needs. If it does not use that product, turn it off in Settings."
                    : $"{name}: Missing permission: {permission}. Add it to the app registration, grant admin consent, then reconnect.");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested
                && ex is HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException)
            {
                // One unreadable source must not hide the others, but it has to be reported.
                result.Failures.Add($"{name}: {ex.Message}");
            }
        }

        // Pending first, so what needs an answer is on top; then the newest.
        var ordered = result.Items.OrderByDescending(i => i.IsPending).ThenByDescending(i => i.Requested, StringComparer.Ordinal).ToList();
        result.Items.Clear();
        result.Items.AddRange(ordered);
        return result;
    }

    private async Task<IEnumerable<RequestItem>> AppConsentAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        var items = new List<RequestItem>();
        foreach (var app in await _graph.GetAllAsync(ConsentRequests + "?$select=id,appId,appDisplayName,pendingScopes", ct))
        {
            var scopes = Array(app, "pendingScopes").Select(s => Text(s, "displayName")).OfType<string>().ToList();
            var subject = (Text(app, "appDisplayName") ?? Text(app, "appId") ?? "(unknown app)")
                + (scopes.Count > 0 ? ": " + string.Join(", ", scopes) : string.Empty);

            // Each user who asked for the app is a request of their own, with their own reason.
            var url = $"{ConsentRequests}/{Uri.EscapeDataString(Text(app, "id") ?? string.Empty)}/userConsentRequests";
            foreach (var request in await _graph.GetAllAsync(url, ct))
            {
                var status = Text(request, "status");
                var pending = Same(status, "InProgress") || Same(status, "Initializing");
                var created = Date(request, "createdDateTime");
                if (!pending && (created is null || created < cutoff))
                {
                    continue;
                }

                items.Add(new RequestItem
                {
                    Type = "App consent",
                    RequestedBy = Person(Child(request, "createdBy") is { } by ? Child(by, "user") : null),
                    Subject = subject,
                    Requested = Stamp(created),
                    Status = pending ? "Pending" : Same(status, "Expired") ? "Expired" : "Completed",
                    Details = Text(request, "reason") ?? string.Empty,
                    IsPending = pending
                });
            }
        }

        return items;
    }

    private async Task<IEnumerable<RequestItem>> ReportedEmailsAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        var since = cutoff.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var submissions = await _graph.GetAllAsync($"{ReportedEmails}?$filter=createdDateTime ge {since}", ct);

        // Admin submissions are the admins' own work; only what users reported is listed.
        return submissions.Where(s => Same(Text(s, "source"), "user")).Select(s =>
        {
            var review = Child(s, "adminReview");
            var verdict = Child(s, "result") is { } result ? Text(result, "category") : null;
            var details = $"Reported as {Words(Text(s, "category"))}. "
                + (verdict is null ? "Microsoft has not finished its analysis." : $"Microsoft's verdict: {Words(verdict)}.");
            if (s.TryGetProperty("attackSimulationInfo", out var simulation) && simulation.ValueKind == JsonValueKind.Object)
            {
                details += " This was an attack simulation.";
            }

            var subject = Text(s, "subject") ?? Text(s, "emailSubject") ?? "(no subject)";
            return new RequestItem
            {
                Type = "Reported email",
                RequestedBy = Person(Child(s, "createdBy") is { } by ? Child(by, "user") : null),
                Subject = Text(s, "sender") is { } sender ? $"{subject} (from {sender})" : subject,
                Requested = Stamp(Date(s, "createdDateTime")),
                Status = review is { } r ? $"Reviewed: {Words(Text(r, "reviewResult"))}" : "Not reviewed",
                Details = details,
                IsPending = review is null
            };
        }).ToList();
    }

    private async Task<IEnumerable<RequestItem>> AccessPackagesAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        var since = cutoff.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        // Two reads, because pending requests are listed whatever their age; a request in both is listed once.
        var recent = await _graph.GetAllAsync($"{AccessRequests}&$filter=createdDateTime ge {since}", ct);
        var pending = await _graph.GetAllAsync($"{AccessRequests}&$filter=state eq 'pendingApproval'", ct);

        return recent.Concat(pending)
            .GroupBy(r => Text(r, "id") ?? Guid.NewGuid().ToString())
            .Select(g => g.First())
            // Requests from the user themselves; admin and system ones are not user requests.
            .Where(r => Text(r, "requestType")?.StartsWith("user", StringComparison.OrdinalIgnoreCase) == true)
            .Select(r =>
            {
                var state = Text(r, "state");
                var package = Child(r, "accessPackage") is { } p ? Text(p, "displayName") : null;
                var removal = Same(Text(r, "requestType"), "userRemove") ? " (remove access)" : string.Empty;
                return new RequestItem
                {
                    Type = "Access package",
                    RequestedBy = Person(Child(r, "requestor")),
                    Subject = (package ?? "(unknown access package)") + removal,
                    Requested = Stamp(Date(r, "createdDateTime")),
                    Status = State(state),
                    Details = Text(r, "justification") ?? string.Empty,
                    IsPending = Same(state, "pendingApproval") || Same(state, "submitted")
                };
            }).ToList();
    }

    private static string State(string? state) => state?.ToLowerInvariant() switch
    {
        "pendingapproval" => "Pending approval",
        "submitted" => "Pending",
        "delivered" => "Approved",
        "partiallydelivered" => "Partly delivered",
        "deliveryfailed" => "Failed",
        null => "Unknown",
        _ => Capital(Words(state))
    };

    /// <summary>"Jane Doe (jane@contoso.com)", from a user identity or an access package requestor.</summary>
    private static string Person(JsonElement? person)
    {
        if (person is not { } p)
        {
            return "(unknown)";
        }

        var name = Text(p, "displayName");
        var address = Text(p, "email") ?? Text(p, "userPrincipalName") ?? Text(p, "principalName");
        return name is null ? address ?? Text(p, "id") ?? "(unknown)"
            : address is null || Same(name, address) ? name : $"{name} ({address})";
    }

    private static string Stamp(DateTimeOffset? date) =>
        date is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>A value such as notJunk as lower-case words: not junk.</summary>
    private static string Words(string? text) =>
        string.IsNullOrEmpty(text) ? "unknown" : string.Concat(text.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + c : c.ToString())).ToLowerInvariant();

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
