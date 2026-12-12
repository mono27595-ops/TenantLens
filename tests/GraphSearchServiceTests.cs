using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using TenantLens.Services;
using TenantLens.Tests.Fakes;
using Xunit;

namespace TenantLens.Tests;

public class GraphSearchServiceTests
{
    // The five queries of an email search, as they appear in the decoded URL.
    private const string UserByMail = "users?$filter=mail eq";
    private const string UserByProxy = "users?$count=true&$filter=proxyAddresses";
    private const string UserByOtherMails = "users?$count=true&$filter=otherMails";
    private const string GroupByMail = "groups?$filter=mail eq";
    private const string GroupByProxy = "groups?$count=true&$filter=proxyAddresses";

    private const string Empty = """{"value":[]}""";

    private static (GraphSearchService Service, FakeGraph Graph) Create(Action<FakeGraph> routes)
    {
        var graph = new FakeGraph();
        routes(graph);
        graph.Get("graph.microsoft.com/v1.0/", Empty);
        return (new GraphSearchService(() => Task.FromResult("token-123"), graph.Client()), graph);
    }

    [Fact]
    public async Task Finds_a_user_by_primary_mail()
    {
        var (service, _) = Create(g => g.Get(UserByMail, """
            {"value":[{"id":"u1","displayName":"Jane Doe","userPrincipalName":"jane@contoso.com","mail":"jane.doe@contoso.com"}]}
            """));

        var item = Assert.Single(await service.SearchAsync("Jane.Doe@contoso.com"));

        Assert.Equal("User", item.ObjectType);
        Assert.Equal("Jane Doe", item.DisplayName);
        Assert.Equal("jane@contoso.com", item.Account);
        Assert.Equal("u1", item.ObjectId);
        Assert.Equal("Primary mail", item.MatchedProperty);
    }

    [Fact]
    public async Task Finds_a_user_by_upn()
    {
        var (service, _) = Create(g => g.Get(UserByMail, """
            {"value":[{"id":"u1","displayName":"Jane Doe","userPrincipalName":"jane@contoso.com","mail":null}]}
            """));

        Assert.Equal("Primary UPN", Assert.Single(await service.SearchAsync("jane@contoso.com")).MatchedProperty);
    }

    [Fact]
    public async Task A_primary_match_is_kept_when_later_queries_find_the_same_user_by_alias()
    {
        var user = """{"id":"u1","displayName":"Jane","userPrincipalName":"jane@contoso.com","mail":"jane@contoso.com","proxyAddresses":["SMTP:jane@contoso.com","smtp:jd@contoso.com"]}""";
        var (service, _) = Create(g => g
            .Get(UserByMail, $$$"""{"value":[{{{user}}}]}""")
            .Get(UserByProxy, $$$"""{"value":[{{{user}}}]}"""));

        Assert.Equal("Primary mail", Assert.Single(await service.SearchAsync("jane@contoso.com")).MatchedProperty);
    }

    [Fact]
    public async Task Aliases_found_by_different_queries_are_combined()
    {
        var aliasOnly = """{"id":"u1","displayName":"Jane","userPrincipalName":"jane@contoso.com","mail":"jane@contoso.com","proxyAddresses":["smtp:jd@contoso.com"]}""";
        var otherOnly = """{"id":"u1","displayName":"Jane","userPrincipalName":"jane@contoso.com","mail":"jane@contoso.com","otherMails":["JD@contoso.com"]}""";
        var (service, _) = Create(g => g
            .Get(UserByProxy, $$$"""{"value":[{{{aliasOnly}}}]}""")
            .Get(UserByOtherMails, $$$"""{"value":[{{{otherOnly}}}]}"""));

        Assert.Equal("Alias (proxy smtp), Alias (otherMails)", Assert.Single(await service.SearchAsync("jd@contoso.com")).MatchedProperty);
    }

    [Fact]
    public async Task A_primary_match_found_later_replaces_an_alias()
    {
        // The first query (mail or UPN) sees only an alias; the second (proxy addresses) finds the primary SMTP address.
        var (service, _) = Create(g => g
            .Get(UserByMail, """{"value":[{"id":"u1","displayName":"Jane","proxyAddresses":["smtp:jd@contoso.com"]}]}""")
            .Get(UserByProxy, """{"value":[{"id":"u1","displayName":"Jane","proxyAddresses":["SMTP:jd@contoso.com"]}]}"""));

        Assert.Equal("Primary (proxy SMTP)", Assert.Single(await service.SearchAsync("jd@contoso.com")).MatchedProperty);
    }

    [Fact]
    public async Task Finds_groups_and_sorts_groups_before_users()
    {
        var (service, _) = Create(g => g
            .Get(UserByMail, """{"value":[{"id":"u1","displayName":"Sales Bot","userPrincipalName":"salesbot@contoso.com","mail":"sales@contoso.com"}]}""")
            .Get(GroupByMail, """{"value":[{"id":"g1","displayName":"Sales","mail":"sales@contoso.com"}]}""")
            .Get(GroupByProxy, """{"value":[{"id":"g2","displayName":"Sales EU","mail":"sales-eu@contoso.com","proxyAddresses":["smtp:sales@contoso.com"]}]}"""));

        var items = await service.SearchAsync("sales@contoso.com");

        Assert.Equal(new[] { "Group", "Group", "User" }, items.Select(i => i.ObjectType));
        Assert.Equal(new[] { "Sales", "Sales EU", "Sales Bot" }, items.Select(i => i.DisplayName));
        Assert.Equal(new[] { "Primary (group mail)", "Alias (proxy smtp)", "Primary mail" }, items.Select(i => i.MatchedProperty));
        Assert.Equal("sales-eu@contoso.com", items[1].Account);
    }

    [Fact]
    public async Task Missing_names_ids_and_unusual_values_are_handled()
    {
        var (service, _) = Create(g => g.Get(UserByProxy, """
            {"value":[
              {"proxyAddresses":["x500:/o=contoso","SIP:jd@contoso.com","smtp:jd@contoso.com",42]},
              {"id":"u2","displayName":"Other","proxyAddresses":"not a list","otherMails":[null]}
            ]}
            """));

        var items = await service.SearchAsync("jd@contoso.com");

        Assert.Equal(2, items.Count);
        var nameless = items.Single(i => i.DisplayName == "(no display name)");
        Assert.True(Guid.TryParse(nameless.ObjectId, out _));
        Assert.Equal("Alias (proxy smtp)", nameless.MatchedProperty);
        Assert.Equal(string.Empty, nameless.Account);
        Assert.Equal("Matched", items.Single(i => i.ObjectId == "u2").MatchedProperty);
    }

    [Fact]
    public async Task Sends_five_queries_with_the_token_and_escapes_quotes()
    {
        var (service, graph) = Create(_ => { });

        await service.SearchAsync("  o'neil@contoso.com ");

        Assert.Equal(5, graph.Requests.Count);
        Assert.All(graph.Requests, r => Assert.Equal("Bearer token-123", r.Authorization));
        Assert.All(graph.Requests, r => Assert.Contains("o''neil@contoso.com", r.Url, StringComparison.Ordinal));
        // Queries on proxyAddresses and otherMails are advanced queries, which need these.
        Assert.All(graph.Requests.Where(r => r.Url.Contains("$count=true", StringComparison.Ordinal)), r => Assert.Equal("eventual", r.ConsistencyLevel));
        Assert.All(graph.Requests.Where(r => !r.Url.Contains("$count=true", StringComparison.Ordinal)), r => Assert.Null(r.ConsistencyLevel));
        Assert.Equal(3, graph.Requests.Count(r => r.ConsistencyLevel == "eventual"));
    }

    [Fact]
    public async Task Characters_that_could_add_query_options_stay_in_the_filter()
    {
        var (service, graph) = Create(_ => { });

        await service.SearchAsync("a&$top=999#x@contoso.com");

        Assert.Equal(5, graph.Requests.Count);
        Assert.All(graph.Requests, r =>
        {
            // Decoded, the text is inside the filter; as sent, its & and # are escaped, so they add nothing to the query.
            Assert.Contains("a&$top=999#x@contoso.com", r.Url, StringComparison.Ordinal);
            Assert.DoesNotContain("&$top=999", r.RawUrl, StringComparison.Ordinal);
            Assert.DoesNotContain("#", r.RawUrl, StringComparison.Ordinal);
            Assert.Single(new Uri(r.RawUrl).Query.Split('&'), p => p.StartsWith("$top=", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task A_refused_query_fails_the_search()
    {
        var (service, _) = Create(g => g.On(r => r.Url.Contains(UserByMail, StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Insufficient privileges")));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => service.SearchAsync("jane@contoso.com"));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
    }

    [Fact]
    public async Task A_response_without_a_value_list_adds_nothing()
    {
        var (service, _) = Create(g => g.Get(UserByMail, """{"@odata.context":"x"}"""));

        Assert.Empty(await service.SearchAsync("jane@contoso.com"));
    }
}
