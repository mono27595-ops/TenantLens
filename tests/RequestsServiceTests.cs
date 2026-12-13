using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Services;
using TenantLens.Tests.Fakes;
using Xunit;

namespace TenantLens.Tests;

public class RequestsServiceTests
{
    private const string Empty = """{"value":[]}""";

    // 30 days before Now is 2026-11-12 12:00 UTC.
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private const string Old = "2026-08-01T12:00:00Z";
    private const string Recent = "2026-12-01T12:00:00Z";

    private static readonly RequestOptions All = new(AppConsent: true, ReportedEmails: true, AccessPackages: true);

    private static string V(params string[] items) => $$$"""{"value":[{{{string.Join(",", items)}}}]}""";

    private static string Local(string utc) =>
        DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static (RequestsService Service, FakeGraph Graph) Create(Action<FakeGraph> routes)
    {
        var graph = new FakeGraph();
        routes(graph);
        graph.Get("https://graph.microsoft.com/", Empty);
        return (new RequestsService(() => Task.FromResult("token-123"), graph.Client()), graph);
    }

    [Fact]
    public async Task App_consent_requests_list_each_user_with_the_app_and_its_permissions()
    {
        var (service, _) = Create(g => g
            .Get("appConsentRequests/a1/userConsentRequests", V(
                $$$$"""{"status":"InProgress","createdDateTime":"{{{{Old}}}}","reason":"Need it for reports","createdBy":{"user":{"displayName":"Jane Doe","userPrincipalName":"jane@contoso.com"}}}""",
                $$$$"""{"status":"Completed","createdDateTime":"{{{{Recent}}}}","createdBy":{"user":{"displayName":"Joe"}}}""",
                $$$$"""{"status":"Expired","createdDateTime":"{{{{Old}}}}","createdBy":{"user":{"displayName":"Old request"}}}"""))
            .Get("appConsentRequests?", V("""{"id":"a1","appDisplayName":"Graph Explorer","pendingScopes":[{"displayName":"User.Read.All"},{"displayName":"openid"}]}""")));

        var result = await service.SearchAsync(All with { ReportedEmails = false, AccessPackages = false }, Now, CancellationToken.None);

        Assert.Empty(result.Failures);
        Assert.Equal(2, result.Items.Count);
        var pending = result.Items[0];
        Assert.Equal("App consent", pending.Type);
        Assert.Equal("Jane Doe (jane@contoso.com)", pending.RequestedBy);
        Assert.Equal("Graph Explorer: User.Read.All, openid", pending.Subject);
        Assert.Equal("Pending", pending.Status);
        Assert.Equal("Need it for reports", pending.Details);
        Assert.Equal(Local(Old), pending.Requested);
        Assert.True(pending.IsPending);

        // An old pending request is listed; an old completed or expired one is not.
        Assert.Equal("Joe", result.Items[1].RequestedBy);
        Assert.Equal("Completed", result.Items[1].Status);
        Assert.False(result.Items[1].IsPending);
    }

    [Fact]
    public async Task Reported_emails_list_only_user_reports_with_the_review_and_Microsofts_verdict()
    {
        var (service, graph) = Create(g => g.Get("threatSubmission/emailThreats", V(
            $$$"""{"source":"user","category":"phishing","subject":"Your invoice","sender":"bad@fabrikam.com","createdDateTime":"{{{Recent}}}","createdBy":{"user":{"displayName":"Jane","email":"jane@contoso.com"}},"result":{"category":"phishing"},"adminReview":null}""",
            $$$"""{"source":"user","category":"notJunk","emailSubject":"Newsletter","createdDateTime":"{{{Old}}}","createdBy":{"user":{"email":"joe@contoso.com"}},"adminReview":{"reviewResult":"notJunk"},"attackSimulationInfo":{"displayName":"Test"}}""",
            $$$"""{"source":"administrator","category":"spam","subject":"Admin's own","createdDateTime":"{{{Recent}}}"}""")));

        var result = await service.SearchAsync(All with { AppConsent = false, AccessPackages = false }, Now, CancellationToken.None);

        Assert.Contains(graph.Requests, r => r.Url.Contains("beta/security/threatSubmission/emailThreats?$filter=createdDateTime ge 2026-11-12T12:00:00Z", StringComparison.Ordinal));
        Assert.Equal(2, result.Items.Count);
        var phish = result.Items[0];
        Assert.Equal("Reported email", phish.Type);
        Assert.Equal("Jane (jane@contoso.com)", phish.RequestedBy);
        Assert.Equal("Your invoice (from bad@fabrikam.com)", phish.Subject);
        Assert.Equal("Not reviewed", phish.Status);
        Assert.Equal("Reported as phishing. Microsoft's verdict: phishing.", phish.Details);
        Assert.True(phish.IsPending);

        var reviewed = result.Items[1];
        Assert.Equal("joe@contoso.com", reviewed.RequestedBy);
        Assert.Equal("Newsletter", reviewed.Subject);
        Assert.Equal("Reviewed: not junk", reviewed.Status);
        Assert.Equal("Reported as not junk. Microsoft has not finished its analysis. This was an attack simulation.", reviewed.Details);
        Assert.False(reviewed.IsPending);
    }

    [Fact]
    public async Task Access_package_requests_list_user_requests_once_with_their_state()
    {
        var waiting = $$$"""{"id":"r1","requestType":"userAdd","state":"pendingApproval","createdDateTime":"{{{Old}}}","justification":"New project","requestor":{"displayName":"Jane","email":"jane@contoso.com"},"accessPackage":{"displayName":"Finance apps"}}""";
        var (service, graph) = Create(g => g
            .Get("state eq 'pendingApproval'", V(waiting))
            .Get("assignmentRequests?", V(
                waiting,
                $$$"""{"id":"r2","requestType":"userRemove","state":"delivered","createdDateTime":"{{{Recent}}}","requestor":{"displayName":"Joe","principalName":"joe@contoso.com"},"accessPackage":{"displayName":"Sales"}}""",
                $$$"""{"id":"r3","requestType":"userAdd","state":"deliveryFailed","createdDateTime":"{{{Recent}}}","requestor":{"displayName":"Ann"}}""",
                $$$"""{"id":"r4","requestType":"adminAdd","state":"delivered","createdDateTime":"{{{Recent}}}"}""")));

        var result = await service.SearchAsync(All with { AppConsent = false, ReportedEmails = false }, Now, CancellationToken.None);

        Assert.Contains(graph.Requests, r => r.Url.Contains("$expand=requestor,accessPackage&$filter=createdDateTime ge 2026-11-12T12:00:00Z", StringComparison.Ordinal));
        Assert.Equal(new[] { "Pending approval", "Approved", "Failed" }, result.Items.Select(i => i.Status).OrderBy(s => s == "Pending approval" ? 0 : 1).ThenBy(s => s == "Approved" ? 0 : 1));
        var first = result.Items[0];
        Assert.Equal("Access package", first.Type);
        Assert.Equal("Jane (jane@contoso.com)", first.RequestedBy);
        Assert.Equal("Finance apps", first.Subject);
        Assert.Equal("New project", first.Details);
        Assert.True(first.IsPending);
        Assert.Contains(result.Items, i => i.Subject == "Sales (remove access)" && i.RequestedBy == "Joe (joe@contoso.com)");
        Assert.Contains(result.Items, i => i.Subject == "(unknown access package)" && i.RequestedBy == "Ann");
    }

    [Fact]
    public async Task A_source_that_cannot_be_read_is_reported_and_the_others_are_kept()
    {
        var (service, _) = Create(g => g
            .On(r => r.Url.Contains("emailThreats", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Insufficient privileges"))
            .On(r => r.Url.Contains("assignmentRequests", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "The tenant needs an AAD Premium P2 license"))
            .On(r => r.Url.Contains("userConsentRequests", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.BadRequest, "Bad request"))
            .Get("appConsentRequests?", V("""{"id":"a1","appDisplayName":"App"}""")));

        var result = await service.SearchAsync(All, Now, CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.Equal(3, result.Failures.Count);
        Assert.StartsWith("App consent requests: 400", result.Failures[0], StringComparison.Ordinal);
        Assert.Equal("Reported emails: Missing permission: ThreatSubmission.Read.All. Add it to the app registration, grant admin consent, then reconnect.", result.Failures[1]);
        Assert.StartsWith("Access package requests: Not licensed", result.Failures[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_chosen_sources_are_read()
    {
        var (service, graph) = Create(_ => { });

        var result = await service.SearchAsync(new RequestOptions(AppConsent: true, ReportedEmails: false, AccessPackages: false), Now, CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.All(graph.Requests, r => Assert.Contains("appConsentRequests", r.Url, StringComparison.Ordinal));
        Assert.All(graph.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task Stops_when_cancelled()
    {
        var (service, graph) = Create(_ => { });
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SearchAsync(All, Now, cancel.Token));
        Assert.Empty(graph.Requests);
    }
}
