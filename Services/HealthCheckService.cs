using System;
using System.Collections.Concurrent;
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

public enum HealthStatus
{
    Pass,
    Issue,
    NotApplicable
}

/// <summary>One recommendation that a check found, shown as its own row under the check.</summary>
public sealed record HealthFinding(string Name, string Details);

/// <summary>The result of one check: its status and a sentence that explains it.</summary>
public sealed record HealthOutcome(HealthStatus Status, string Details)
{
    /// <summary>Recommendations the check found, each shown as its own row with the Issue result.</summary>
    public IReadOnlyList<HealthFinding> Findings { get; init; } = System.Array.Empty<HealthFinding>();

    public static HealthOutcome Pass(string details) => new(HealthStatus.Pass, details);
    public static HealthOutcome Issue(string details) => new(HealthStatus.Issue, details);
    public static HealthOutcome NotApplicable(string details) => new(HealthStatus.NotApplicable, details);
}

/// <summary>
/// Checks settings and objects across the tenant and reports each as Pass, Issue or n/a. It reads Microsoft Graph,
/// and the Defender for Endpoint API with GET requests only, and public DNS records. It also lists the open
/// recommendations of Microsoft's own panels, one row each.
/// A check whose permission, licence or feature is missing reports n/a instead of failing the others.
/// </summary>
public sealed partial class HealthCheckService
{
    private const string Graph = "https://graph.microsoft.com/v1.0/";
    private const string Beta = "https://graph.microsoft.com/beta/";
    private const string DefenderResource = "https://api.securitycenter.microsoft.com";
    private const string DefenderApi = DefenderResource + "/api/";
    private const int MaxParallel = 4;

    // One URL for the organization profile, so the checks that use it share a single read.
    private const string OrganizationUrl = Graph + "organization?$select=id,onPremisesSyncEnabled,onPremisesLastSyncDateTime,"
        + "technicalNotificationMails,securityComplianceNotificationMails";

    /// <summary>Days before an expiry date that a certificate, secret or token is reported.</summary>
    private const int ExpiryWarningDays = 60;

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(2) };

    private readonly GraphReader _graph;
    private readonly GraphReader _defender;
    private readonly IDnsLookup _dns;
    private readonly Func<string, CancellationToken, Task<string>> _token;
    private readonly HttpClient _http;

    // Several checks read the same data, such as the device list or the Conditional Access policies: read it once.
    private readonly ConcurrentDictionary<string, Lazy<Task<List<JsonElement>>>> _lists = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<JsonElement>>> _items = new();

    private CancellationToken _ct;
    private DateTimeOffset _now;

    private sealed record Check(string Area, string Name, string Needs, Func<Task<HealthOutcome>> Run);

    /// <param name="token">App token for a resource: Graph or the Defender API.</param>
    /// <param name="dns">The DNS lookup; the Windows resolver when null. Tests pass a fake.</param>
    public HealthCheckService(Func<string, CancellationToken, Task<string>> token, HttpClient? http = null, IDnsLookup? dns = null)
    {
        _token = token;
        _http = http ?? SharedHttp;
        _graph = new GraphReader(() => token(AppOnlyAuthService.GraphResource, _ct), _http);
        _defender = new GraphReader(() => token(DefenderResource, _ct), _http, new Uri(DefenderResource).Host);
        _dns = dns ?? new WindowsDnsLookup();
    }

    /// <summary>The areas the checks belong to, in the order they run, so the window can offer them as options.</summary>
    public static IReadOnlyList<string> Areas { get; } = new[]
    {
        AreaConnectors, AreaIdentity, AreaApplications, AreaIntune, AreaDefender, AreaEmail, AreaSharePoint, AreaLicensing, AreaRecommendations
    };

    /// <summary>The number of checks in the areas, or in all areas when null, for progress.</summary>
    /// <summary>The products the tenant uses; checks for other products are skipped. Null runs every check.</summary>
    public IReadOnlyCollection<string>? UsedProducts { get; init; }

    public int CheckCount(IReadOnlyCollection<string>? areas = null) => Checks(areas).Count;

    /// <param name="now">The current time; expiry and inactivity are measured from it.</param>
    /// <param name="done">Reports how many checks have finished.</param>
    /// <param name="areas">The areas to check; all when null.</param>
    public async Task<List<HealthCheckItem>> RunAsync(DateTimeOffset now, IProgress<int>? done, CancellationToken ct, IReadOnlyCollection<string>? areas = null)
    {
        _now = now;
        _ct = ct;
        var checks = Checks(areas);
        var finished = 0;
        using var gate = new SemaphoreSlim(MaxParallel);
        var outcomes = await Task.WhenAll(checks.Select(async check =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await RunOneAsync(check);
            }
            finally
            {
                gate.Release();
                done?.Report(Interlocked.Increment(ref finished));
            }
        }));

        return checks.Zip(outcomes, Rows).SelectMany(rows => rows).ToList();
    }

    /// <summary>The check's own row, then a row for each recommendation it found.</summary>
    private static IEnumerable<HealthCheckItem> Rows(Check check, HealthOutcome outcome)
    {
        yield return new HealthCheckItem
        {
            Area = check.Area,
            Check = check.Name,
            Result = outcome.Status switch
            {
                HealthStatus.Pass => "Pass",
                HealthStatus.Issue => "Issue",
                _ => "n/a"
            },
            Details = outcome.Details,
            Needs = check.Needs
        };
        foreach (var finding in outcome.Findings)
        {
            yield return new HealthCheckItem
            {
                Area = check.Area,
                Check = finding.Name,
                Result = "Issue",
                Details = finding.Details,
                Needs = check.Needs,
                IsRecommendation = true
            };
        }
    }

    private Task<HealthOutcome> RunOneAsync(Check check) => RunCheckAsync(check.Run, check.Needs, _ct);

    private List<Check> Checks(IReadOnlyCollection<string>? areas = null) =>
        AllChecks().Where(c => (areas is null || areas.Contains(c.Area)) && Available(c, UsedProducts)).ToList();

    private List<Check> AllChecks()
    {
        var checks = new List<Check>();
        checks.AddRange(ConnectorChecks());
        checks.AddRange(IdentityChecks());
        checks.AddRange(PolicyChecks());
        checks.AddRange(ApplicationChecks());
        checks.AddRange(IntuneChecks());
        checks.AddRange(DefenderChecks());
        checks.AddRange(EmailDnsChecks());
        checks.AddRange(SharePointAndLicensingChecks());
        checks.AddRange(RecommendationChecks());
        return checks;
    }

    // Shared reading, cached for the run.

    private Task<List<JsonElement>> List(string url, bool eventual = false) =>
        _lists.GetOrAdd(url, u => new Lazy<Task<List<JsonElement>>>(() => _graph.GetAllAsync(u, _ct, eventual))).Value;

    private Task<List<JsonElement>> DefenderList(string url) =>
        _lists.GetOrAdd(url, u => new Lazy<Task<List<JsonElement>>>(() => _defender.GetAllAsync(u, _ct))).Value;

    private Task<JsonElement> Item(string url) =>
        _items.GetOrAdd(url, u => new Lazy<Task<JsonElement>>(async () =>
        {
            using var document = await _graph.GetAsync(u, _ct);
            return document.RootElement.Clone();
        })).Value;
}
