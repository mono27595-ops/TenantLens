using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Services;
using TenantLens.Tests.Fakes;
using Xunit;

namespace TenantLens.Tests;

public sealed class SharePointStorageServiceTests
{
    private const long GB = 1L << 30;

    private static string V(params string[] items) => $$$"""{"value":[{{{string.Join(",", items)}}}]}""";

    private static string Folder(string id, string name, long bytes) =>
        $$$"""{"id":"{{{id}}}","name":"{{{name}}}","size":{{{bytes}}},"folder":{"childCount":1},"webUrl":"https://contoso.sharepoint.com/sites/projects/{{{name}}}"}""";

    /// <summary>
    /// Projects has a 50 GB library: Big (30 GB) holds Sub (20 GB), which holds Deep (12 GB); Mid (10 GB) cannot be
    /// opened; Tiny (1 GB) and a 15 GB file are not folders that count. Small has a 1 GB library, and the OneDrive is
    /// never read.
    /// </summary>
    /// <param name="first">Answers registered before the tenant's, so they win for the same address.</param>
    private static FakeGraph Tenant(Action<FakeGraph>? first = null)
    {
        var graph = new FakeGraph();
        first?.Invoke(graph);
        graph.Get("sites/getAllSites", V(
            """{"id":"contoso.sharepoint.com,a,1","displayName":"Projects","webUrl":"https://contoso.sharepoint.com/sites/projects"}""",
            """{"id":"contoso.sharepoint.com,b,2","displayName":"Small","webUrl":"https://contoso.sharepoint.com/sites/small"}""",
            """{"id":"contoso-my.sharepoint.com,o,3","displayName":"Jane Doe","webUrl":"https://contoso-my.sharepoint.com/personal/jane"}"""));
        graph.Get("sites/contoso.sharepoint.com,a,1/drives", V("""{"id":"dA","name":"Documents"}"""));
        graph.Get("sites/contoso.sharepoint.com,b,2/drives", V("""{"id":"dB","name":"Documents"}"""));
        graph.Get("drives/dA/root?", $$$"""{"size":{{{50 * GB}}}}""");
        graph.Get("drives/dB/root?", $$$"""{"size":{{{GB}}}}""");
        graph.Get("drives/dA/root/children", V(
            Folder("f1", "Big", 30 * GB),
            Folder("f2", "Tiny", GB),
            $$$"""{"id":"z1","name":"Huge.zip","size":{{{15 * GB}}},"file":{}}""",
            Folder("f3", "Mid", 10 * GB)));
        graph.Get("drives/dA/items/f1/children", V(Folder("f4", "Sub", 20 * GB), Folder("f6", "SubSmall", 2 * GB)));
        graph.Get("drives/dA/items/f3/children", """{"error":{"code":"accessDenied","message":"Access denied"}}""", HttpStatusCode.Forbidden);
        graph.Get("drives/dA/items/f4/children", V(Folder("f5", "Deep", 12 * GB)));
        graph.Get("drives/dA/items/f5/children", V(Folder("f7", "Deeper", 11 * GB)));
        return graph;
    }

    private static Task<SharePointStorageResult> SearchAsync(FakeGraph graph, long minimum, int depth, IProgress<SharePointStorageProgress>? progress = null, CancellationToken ct = default) =>
        new SharePointStorageService(() => Task.FromResult("token"), graph.Client()).SearchAsync(new SharePointStorageOptions(minimum, depth), progress, ct);

    [Fact]
    public async Task Lists_folders_of_at_least_the_minimum_size_largest_first_down_to_the_depth()
    {
        var graph = Tenant();

        var result = await SearchAsync(graph, 5 * GB, 3);

        Assert.Equal(new[] { "Big", "Sub", "Deep", "Mid" }, result.Items.Select(i => i.Name));
        Assert.Equal(new[] { "30 GB", "20 GB", "12 GB", "10 GB" }, result.Items.Select(i => i.Size));
        Assert.Equal("Projects › Documents", result.Items[0].Location);
        Assert.Equal("Projects › Documents › Big › Sub", result.Items[2].Location);
        Assert.Equal("https://contoso.sharepoint.com/sites/projects/Big", result.Items[0].Url);
        Assert.Equal(4, result.Found);
        Assert.Equal((2, 2), (result.SitesDone, result.SitesTotal));
        Assert.False(result.Stopped);
        Assert.All(graph.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task Folders_and_libraries_below_the_minimum_and_OneDrives_are_never_opened()
    {
        var graph = Tenant();

        await SearchAsync(graph, 5 * GB, 3);

        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("items/f2/children", StringComparison.Ordinal));
        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("items/f6/children", StringComparison.Ordinal));
        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("drives/dB/root/children", StringComparison.Ordinal));
        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("contoso-my", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1, new[] { "Big", "Mid" })]
    [InlineData(2, new[] { "Big", "Sub", "Mid" })]
    [InlineData(3, new[] { "Big", "Sub", "Deep", "Mid" })]
    [InlineData(9, new[] { "Big", "Sub", "Deep", "Mid" })]
    public async Task The_depth_decides_how_many_levels_below_a_library_are_listed(int depth, string[] names)
    {
        var graph = Tenant();

        var result = await SearchAsync(graph, 5 * GB, depth);

        Assert.Equal(names, result.Items.Select(i => i.Name));
        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("items/f5/children", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_folder_that_cannot_be_opened_is_listed_and_reported()
    {
        var result = await SearchAsync(Tenant(), 5 * GB, 2);

        Assert.Contains(result.Items, i => i.Name == "Mid");
        var failure = Assert.Single(result.Failures);
        Assert.StartsWith("Projects › Documents › Mid: 403", failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_site_whose_libraries_cannot_be_listed_is_reported_and_the_others_still_searched()
    {
        var graph = Tenant(g => g.Get("sites/contoso.sharepoint.com,b,2/drives", """{"error":{"code":"accessDenied","message":"Access denied"}}""", HttpStatusCode.Forbidden));

        var result = await SearchAsync(graph, 5 * GB, 1);

        Assert.Equal(new[] { "Big", "Mid" }, result.Items.Select(i => i.Name));
        var failure = Assert.Single(result.Failures);
        Assert.StartsWith("Small: libraries could not be listed: 403", failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task At_most_100_folders_are_listed_and_all_that_were_found_are_counted()
    {
        var graph = new FakeGraph();
        graph.Get("sites/getAllSites", V("""{"id":"contoso.sharepoint.com,a,1","displayName":"Projects","webUrl":"https://contoso.sharepoint.com/sites/projects"}"""));
        graph.Get("sites/contoso.sharepoint.com,a,1/drives", V("""{"id":"dA","name":"Documents"}"""));
        graph.Get("drives/dA/root?", $$$"""{"size":{{{500 * GB}}}}""");
        graph.Get("drives/dA/root/children", V(Enumerable.Range(1, 105).Select(n => Folder("f" + n, "Folder " + n, n * GB)).ToArray()));

        var result = await SearchAsync(graph, 0, 1);

        Assert.Equal(SharePointStorageService.MaxResults, result.Items.Count);
        Assert.Equal(105, result.Found);
        Assert.Equal("Folder 105", result.Items[0].Name);
        Assert.Equal("Folder 6", result.Items[^1].Name);
    }

    [Fact]
    public async Task Stop_keeps_what_was_found_and_says_it_stopped()
    {
        using var stop = new CancellationTokenSource();
        var progress = new StopOnFirstReport(stop);

        var result = await SearchAsync(Tenant(), 5 * GB, 3, progress, stop.Token);

        Assert.True(result.Stopped);
        Assert.Equal(2, result.SitesTotal);
        Assert.Empty(result.Items);
    }

    /// <summary>Stops the search as soon as the number of sites is known, before any site is searched.</summary>
    private sealed class StopOnFirstReport(CancellationTokenSource stop) : IProgress<SharePointStorageProgress>
    {
        public void Report(SharePointStorageProgress value) => stop.Cancel();
    }
}
