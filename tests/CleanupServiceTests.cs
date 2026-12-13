using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;
using TenantLens.Services;
using TenantLens.Tests.Fakes;
using Xunit;

namespace TenantLens.Tests;

public class CleanupServiceTests
{
    private const string V1 = "https://graph.microsoft.com/v1.0/";
    private const string Users = "v1.0/users?";
    private const string Devices = "v1.0/devices?";
    private const string ManagedDevices = "v1.0/deviceManagement/managedDevices?";
    private const string Groups = "v1.0/groups?";
    private const string Empty = """{"value":[]}""";

    // 90 days before Now is 2026-09-13 12:00 UTC.
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private const string Old = "2026-08-01T12:00:00Z";
    private const string Recent = "2026-12-01T12:00:00Z";

    private static readonly CleanupOptions All = new(InactiveUsers: true, EntraDevices: true, IntuneDevices: true, EmptyGroups: true);

    private static (CleanupService Service, FakeGraph Graph) Create(Action<FakeGraph> routes)
    {
        var graph = new FakeGraph();
        routes(graph);
        // Every area not set up by the test: nothing found.
        graph.Get(V1, Empty);
        return (new CleanupService(() => Task.FromResult("token-123"), graph.Client()), graph);
    }

    private static Task<CleanupResult> Search(CleanupService service, CleanupOptions? options = null, CancellationToken ct = default) =>
        service.SearchAsync(options ?? All, Now, ct);

    /// <summary>The date as the app shows it: the local date of the moment.</summary>
    private static string Day(string iso) =>
        DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string User(string id, string? signIn = null, string? nonInteractive = null, string created = "2025-01-01T12:00:00Z",
        string type = "Member", bool enabled = true, string extra = "")
    {
        var activity = signIn is null && nonInteractive is null ? "null"
            : $$$"""{"lastSignInDateTime":{{{Json(signIn)}}},"lastNonInteractiveSignInDateTime":{{{Json(nonInteractive)}}}}""";
        return $$$"""{"id":"{{{id}}}","displayName":"User {{{id}}}","userPrincipalName":"{{{id}}}@contoso.com","accountEnabled":{{{(enabled ? "true" : "false")}}},"userType":"{{{type}}}","createdDateTime":"{{{created}}}","signInActivity":{{{activity}}}{{{extra}}}}""";
    }

    private static string Json(string? value) => value is null ? "null" : $"\"{value}\"";

    private static string Page(params string[] items) => $$$"""{"value":[{{{string.Join(",", items)}}}]}""";

    [Fact]
    public async Task Users_without_a_sign_in_for_90_days_are_listed()
    {
        var (service, graph) = Create(g => g.Get(Users, Page(
            User("old", signIn: Old),
            User("recent", signIn: Recent),
            User("background", signIn: Old, nonInteractive: Recent))));

        var result = await Search(service);

        var item = Assert.Single(result.Items);
        Assert.Equal("User", item.Type);
        Assert.Equal("User old", item.Name);
        Assert.Equal("old@contoso.com", item.Details);
        Assert.Equal(Day(Old), item.LastActivity);
        Assert.Equal("No sign-in for 90 days", item.Reason);
        Assert.Equal("Enabled", item.Status);
        Assert.Equal("old", item.ObjectId);
        Assert.Empty(result.Failures);

        var request = Assert.Single(graph.Requests, r => r.Url.Contains(Users, StringComparison.Ordinal));
        Assert.Contains("signInActivity", request.Url, StringComparison.Ordinal);
        Assert.Equal("Bearer token-123", request.Authorization);
        Assert.All(graph.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task A_user_who_never_signed_in_is_listed_only_once_the_account_is_older_than_the_period()
    {
        var (service, _) = Create(g => g.Get(Users, Page(
            User("never-old", created: "2026-01-01T12:00:00Z"),
            User("never-new", created: "2026-11-30T12:00:00Z"))));

        var item = Assert.Single((await Search(service)).Items);

        Assert.Equal("never-old", item.ObjectId);
        Assert.Equal("Never", item.LastActivity);
        Assert.Equal("Never signed in", item.Reason);
        Assert.Equal(Day("2026-01-01T12:00:00Z"), item.Created);
    }

    [Fact]
    public async Task Guests_disabled_and_synced_users_are_marked()
    {
        var (service, _) = Create(g => g.Get(Users, Page(
            User("guest", signIn: Old, type: "Guest"),
            User("synced", signIn: Old, enabled: false, extra: ""","onPremisesSyncEnabled":true"""))));

        var items = (await Search(service)).Items.ToDictionary(i => i.ObjectId);

        Assert.Equal("Guest", items["guest"].Type);
        Assert.Equal("Disabled", items["synced"].Status);
        Assert.Equal("synced@contoso.com · synced from on-premises", items["synced"].Details);
    }

    [Fact]
    public async Task Entra_devices_without_a_sign_in_for_90_days_are_listed()
    {
        var (service, _) = Create(g => g.Get(Devices, Page(
            """{"id":"d1","displayName":"PC-OLD","operatingSystem":"Windows","operatingSystemVersion":"10.0.26100","trustType":"AzureAd","accountEnabled":true,"approximateLastSignInDateTime":"2026-08-01T12:00:00Z","registrationDateTime":"2025-01-01T12:00:00Z"}""",
            """{"id":"d2","displayName":"PC-NEW","approximateLastSignInDateTime":"2026-12-01T12:00:00Z"}""",
            """{"id":"d3","displayName":"PC-HYBRID","trustType":"ServerAd","accountEnabled":false,"approximateLastSignInDateTime":null,"registrationDateTime":"2025-01-01T12:00:00Z","onPremisesSyncEnabled":true}""",
            """{"id":"d4","displayName":"PHONE","operatingSystem":"iOS","trustType":"Workplace","approximateLastSignInDateTime":"2026-08-01T12:00:00Z"}""")));

        var items = (await Search(service)).Items.ToDictionary(i => i.ObjectId);

        Assert.Equal(new[] { "d1", "d3", "d4" }, items.Keys.Order());
        Assert.Equal("Entra device", items["d1"].Type);
        Assert.Equal("Windows 10.0.26100 · Entra joined", items["d1"].Details);
        Assert.Equal(Day(Old), items["d1"].LastActivity);
        Assert.Equal("Enabled", items["d1"].Status);
        Assert.Equal("No sign-in for 90 days", items["d1"].Reason);
        Assert.Equal("Hybrid joined · synced from on-premises", items["d3"].Details);
        Assert.Equal("Never", items["d3"].LastActivity);
        Assert.Equal("Never signed in", items["d3"].Reason);
        Assert.Equal("Disabled", items["d3"].Status);
        Assert.Equal("iOS · Entra registered", items["d4"].Details);
        Assert.Equal("n/a", items["d4"].Status);
    }

    [Fact]
    public async Task Intune_devices_that_did_not_check_in_for_90_days_are_listed()
    {
        var (service, _) = Create(g => g.Get(ManagedDevices, Page(
            """{"id":"m1","deviceName":"LAPTOP-1","operatingSystem":"Windows","osVersion":"10.0.22631","userPrincipalName":"jane@contoso.com","lastSyncDateTime":"2026-08-01T12:00:00Z","enrolledDateTime":"2025-01-01T12:00:00Z"}""",
            """{"id":"m2","deviceName":"LAPTOP-2","lastSyncDateTime":"2026-12-01T12:00:00Z"}""",
            """{"id":"m3","deviceName":"NEVER-SYNCED","lastSyncDateTime":"0001-01-01T00:00:00Z","enrolledDateTime":"2025-01-01T12:00:00Z","userId":"","userPrincipalName":""}""",
            """{"id":"m4","deviceName":"USER-ID-ONLY","userId":"u1","lastSyncDateTime":"2026-08-01T12:00:00Z"}""")));

        var items = (await Search(service)).Items.ToDictionary(i => i.ObjectId);

        Assert.Equal(new[] { "m1", "m3", "m4" }, items.Keys.Order());
        Assert.Equal("Intune device", items["m1"].Type);
        Assert.Equal("LAPTOP-1", items["m1"].Name);
        Assert.Equal("Windows 10.0.22631 · jane@contoso.com", items["m1"].Details);
        Assert.Equal(Day(Old), items["m1"].LastActivity);
        Assert.Equal("Primary user assigned", items["m1"].Status);
        Assert.Equal("No check-in for 90 days", items["m1"].Reason);
        Assert.Equal("Never checked in", items["m3"].Reason);
        Assert.Equal("Never", items["m3"].LastActivity);
        Assert.Equal("No primary user", items["m3"].Status);
        Assert.Equal("Primary user assigned", items["m4"].Status);
    }

    [Fact]
    public async Task Groups_without_members_are_listed_with_their_type()
    {
        var (service, graph) = Create(g => g.Get(Groups, Page(
            """{"id":"g1","displayName":"Team","groupTypes":["Unified"],"mailEnabled":true,"securityEnabled":false,"createdDateTime":"2025-01-01T12:00:00Z","members":[]}""",
            """{"id":"g2","displayName":"Dynamic","groupTypes":["DynamicMembership"],"securityEnabled":true,"members":[]}""",
            """{"id":"g3","displayName":"Mail security","groupTypes":[],"mailEnabled":true,"securityEnabled":true,"members":[]}""",
            """{"id":"g4","displayName":"Distribution","groupTypes":[],"mailEnabled":true,"securityEnabled":false,"onPremisesSyncEnabled":true,"members":[]}""",
            """{"id":"g5","displayName":"Has members","groupTypes":[],"securityEnabled":true,"members":[{"id":"u1"}]}""",
            """{"id":"g6","displayName":"Unknown members","groupTypes":[],"securityEnabled":true}""",
            """{"id":"g7","displayName":"Neither","members":[]}""")));

        var items = (await Search(service)).Items.ToDictionary(i => i.ObjectId);

        Assert.Equal(new[] { "g1", "g2", "g3", "g4", "g7" }, items.Keys.Order());
        Assert.Equal("Group", items["g1"].Type);
        Assert.Equal("Microsoft 365", items["g1"].Details);
        Assert.Equal(Day("2025-01-01T12:00:00Z"), items["g1"].Created);
        Assert.Equal("n/a", items["g1"].LastActivity);
        Assert.Equal("No members", items["g1"].Reason);
        Assert.Equal("n/a", items["g1"].Status);
        Assert.Equal("Security, dynamic", items["g2"].Details);
        Assert.Equal("Mail-enabled security", items["g3"].Details);
        Assert.Equal("Distribution list · synced from on-premises", items["g4"].Details);
        Assert.Equal("n/a", items["g4"].Status);
        Assert.Equal("Group", items["g7"].Details);
        Assert.Contains(graph.Requests, r => r.Url.Contains("$expand=members($select=id)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Areas_that_are_switched_off_are_not_read()
    {
        var (service, graph) = Create(_ => { });

        await Search(service, new CleanupOptions(InactiveUsers: false, EntraDevices: true, IntuneDevices: false, EmptyGroups: false));

        var request = Assert.Single(graph.Requests);
        Assert.Contains(Devices, request.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_area_that_cannot_be_read_is_reported_and_the_others_are_still_listed()
    {
        var (service, _) = Create(g => g
            .On(r => r.Url.Contains(Users, StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Neither tenant is B2C or tenant doesn't have premium license"))
            .Get(Groups, Page("""{"id":"g1","displayName":"Empty","members":[]}""")));

        var result = await Search(service);

        Assert.Equal("g1", Assert.Single(result.Items).ObjectId);
        var failure = Assert.Single(result.Failures);
        Assert.StartsWith("Users: 403", failure, StringComparison.Ordinal);
        Assert.Contains("premium license", failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_page_is_read()
    {
        var (service, _) = Create(g => g
            .Get("skiptoken=2", Page(User("second", signIn: Old)))
            .Get(Users, $$$"""{"value":[{{{User("first", signIn: Old)}}}],"@odata.nextLink":"{{{V1}}}users?$skiptoken=2"}"""));

        var result = await Search(service, new CleanupOptions(InactiveUsers: true, EntraDevices: false, IntuneDevices: false, EmptyGroups: false));

        Assert.Equal(new[] { "first", "second" }, result.Items.Select(i => i.ObjectId).Order());
    }

    [Fact]
    public async Task A_next_page_on_another_host_is_not_followed()
    {
        var (service, graph) = Create(g => g.Get(Users, $$$"""{"value":[{{{User("first", signIn: Old)}}}],"@odata.nextLink":"https://evil.example.com/users?page=2"}"""));

        var result = await Search(service, new CleanupOptions(InactiveUsers: true, EntraDevices: false, IntuneDevices: false, EmptyGroups: false));

        Assert.Empty(result.Items);
        Assert.Contains("another host", Assert.Single(result.Failures), StringComparison.Ordinal);
        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("evil.example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_number_of_days_can_be_changed()
    {
        var (service, _) = Create(g => g.Get(Users, Page(User("forty-days", signIn: "2026-11-02T12:00:00Z"))));

        var ninety = await Search(service);
        var thirty = await Search(service, All with { Days = 30 });

        Assert.Empty(ninety.Items);
        var item = Assert.Single(thirty.Items);
        Assert.Equal("forty-days", item.ObjectId);
        Assert.Equal("No sign-in for 30 days", item.Reason);
    }

    [Fact]
    public async Task Throttled_requests_are_retried()
    {
        var (service, graph) = Create(g => g.Sequence(Users,
            () => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero) } },
            () => FakeGraph.Json(Page(User("old", signIn: Old)))));

        var result = await Search(service, new CleanupOptions(InactiveUsers: true, EntraDevices: false, IntuneDevices: false, EmptyGroups: false));

        Assert.Equal("old", Assert.Single(result.Items).ObjectId);
        Assert.Equal(2, graph.Requests.Count);
    }

    [Fact]
    public async Task Cancelling_stops_the_search_instead_of_reporting_a_failure()
    {
        using var stop = new CancellationTokenSource();
        var (service, graph) = Create(g => g.On(r => r.Url.Contains(Users, StringComparison.Ordinal), _ =>
        {
            stop.Cancel();
            return FakeGraph.Json(Page(User("old", signIn: Old)));
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Search(service, ct: stop.Token));
        Assert.Single(graph.Requests);
    }

    [Fact]
    public void A_new_item_starts_empty()
    {
        var item = new CleanupItem();

        Assert.Equal(string.Empty, item.Type + item.Name + item.Details + item.LastActivity + item.Created + item.Reason + item.Status + item.ObjectId);
    }
}
