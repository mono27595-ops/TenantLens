using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;
using TenantLens.Services;
using TenantLens.Tests.Fakes;
using Xunit;

namespace TenantLens.Tests;

public class SharePointAccessServiceTests
{
    private const string Graph = "https://graph.microsoft.com/v1.0/";
    private const string Site = "https://contoso.sharepoint.com/sites/marketing";
    private const string OneDrive = "https://contoso-my.sharepoint.com/personal/jane_contoso_com";
    private const string Empty = """{"value":[]}""";

    // Jane is a direct member of Sales, and through Sales a member of All Staff. She owns the Microsoft 365 group Team.
    private const string Jane = """{"id":"u1","displayName":"Jane Doe","userPrincipalName":"jane@contoso.com","mail":"jane.doe@contoso.com","userType":"Member"}""";
    private const string ReadBySales = """{"id":"pSales","roles":["read"],"grantedToV2":{"group":{"id":"g1","displayName":"Sales"}}}""";
    private const string ReadByAllStaff = """{"id":"pStaff","roles":["read"],"grantedToV2":{"group":{"id":"g2","displayName":"All Staff"}}}""";
    private const string EditByJane = """{"id":"pJane","roles":["write"],"grantedToV2":{"user":{"id":"u1","displayName":"Jane Doe"}}}""";

    /// <summary>A fake tenant. Routes a test adds come first, so they replace the defaults.</summary>
    private sealed class Tenant
    {
        public FakeGraph Graph { get; } = new();

        /// <summary>The answer of the batch request for each item ID; items not listed have no permissions.</summary>
        public Dictionary<string, (int Status, string Body)> Items { get; } = new();

        public List<string> TokenResources { get; } = new();

        public static (int, string) Permissions(params string[] permissions) => (200, $$$"""{"value":[{{{string.Join(",", permissions)}}}]}""");

        public async Task<(SharePointScanResult Result, List<SharePointAccessItem> Found, List<SharePointScanProgress> Progress)> SearchAsync(
            string person = "jane@contoso.com", bool oneDrive = false, bool inherited = true, CancellationToken ct = default)
        {
            Graph
                .Get($"{SharePointAccessServiceTests.Graph}users/jane@contoso.com?", Jane)
                .Get("users/u1/transitiveMemberOf", """
                    {"value":[{"@odata.type":"#microsoft.graph.group","id":"g1","displayName":"Sales"},
                              {"@odata.type":"#microsoft.graph.group","id":"g2","displayName":"All Staff"},
                              {"@odata.type":"#microsoft.graph.directoryRole","id":"r1","displayName":"Reports Reader"}]}
                    """)
                .Get("users/u1/memberOf", """{"value":[{"@odata.type":"#microsoft.graph.group","id":"g1","displayName":"Sales"}]}""")
                .Get("users/u1/ownedObjects", """{"value":[{"@odata.type":"#microsoft.graph.group","id":"team","displayName":"Team"}]}""")
                .Get("groups/g1/memberOf", """{"value":[{"@odata.type":"#microsoft.graph.group","id":"g2","displayName":"All Staff"}]}""")
                .Get("groups/g2/memberOf", Empty)
                .Get("sites/getAllSites", $$$"""
                    {"value":[{"id":"s1","displayName":"Marketing","name":"marketing","webUrl":"{{{Site}}}/"},
                              {"id":"s2","name":"Jane Doe","webUrl":"{{{OneDrive}}}"},
                              {"id":"s3","displayName":"Broken","webUrl":"not a url"},
                              {"displayName":"No ID","webUrl":"https://contoso.sharepoint.com/sites/noid"}]}
                    """)
                .Get($"{Site}/_api/web/siteusers", Empty)
                .Get($"{OneDrive}/_api/web/siteusers", Empty)
                .Get("sites/s1/drives", $$$"""{"value":[{"id":"d1","name":"Documents","webUrl":"{{{Site}}}/Shared Documents"}]}""")
                .Get("sites/s2/drives", Empty)
                .Get("drives/d1/root?$select=id", """{"id":"root"}""")
                .Get("/permissions", Empty)
                .Get("/children", Empty)
                .On(r => r.Method == HttpMethod.Post && r.Url.EndsWith("$batch", StringComparison.Ordinal), Batch);

            var service = new SharePointAccessService((resource, _) =>
            {
                lock (TokenResources)
                {
                    TokenResources.Add(resource);
                }
                return Task.FromResult("token-for-" + resource);
            }, Graph.Client());

            var found = new Collect<SharePointAccessItem>();
            var progress = new Collect<SharePointScanProgress>();
            var result = await service.SearchAsync(person, oneDrive, inherited, found, progress, ct);
            return (result, found.Items, progress.Items);
        }

        private HttpResponseMessage Batch(SentRequest request)
        {
            using var body = JsonDocument.Parse(request.Body!);
            var responses = body.RootElement.GetProperty("requests").EnumerateArray().Select(r =>
            {
                Assert.Equal("GET", r.GetProperty("method").GetString());
                var url = r.GetProperty("url").GetString()!;
                var itemId = Uri.UnescapeDataString(url.Split("/items/")[1].Split("/permissions")[0]);
                var (status, response) = Items.TryGetValue(itemId, out var answer) ? answer : (200, Empty);
                return $$$"""{"id":"{{{r.GetProperty("id").GetString()}}}","status":{{{status}}},"body":{{{response}}}}""";
            });
            return FakeGraph.Json($$$"""{"responses":[{{{string.Join(",", responses)}}}]}""");
        }
    }

    [Fact]
    public async Task Lists_sites_where_the_person_is_an_admin()
    {
        var tenant = new Tenant();
        tenant.Graph.Get($"{Site}/_api/web/siteusers", """{"value":[{"LoginName":"i:0#.f|membership|admin@contoso.com"},{"LoginName":"i:0#.f|membership|jane@contoso.com"}]}""");

        var (result, found, _) = await tenant.SearchAsync();

        var site = Assert.Single(found);
        Assert.Equal("Site", site.Type);
        Assert.Equal("Marketing", site.Site);
        Assert.Equal("(entire site)", site.Path);
        Assert.Equal(Site, site.Url);
        Assert.Equal("Site admin", site.Access);
        Assert.Equal("Direct", site.Via);
        Assert.Equal(1, result.Found);
        Assert.Equal("Jane Doe", result.User!.DisplayName);
    }

    [Fact]
    public async Task Lists_a_library_shared_with_a_nested_group()
    {
        var tenant = new Tenant();
        tenant.Graph.Get("drives/d1/items/root/permissions", $$$"""{"value":[{{{ReadByAllStaff}}}]}""");

        var (_, found, _) = await tenant.SearchAsync();

        var library = Assert.Single(found);
        Assert.Equal("Library", library.Type);
        Assert.Equal("Documents", library.Path);
        Assert.Equal($"{Site}/Shared Documents", library.Url);
        Assert.Equal("Read", library.Access);
        Assert.Equal("Entra group 'All Staff' (member through 'Sales')", library.Via);
    }

    [Fact]
    public async Task Folders_and_files_show_their_own_and_inherited_access()
    {
        var tenant = new Tenant();
        tenant.Graph
            .Get("drives/d1/items/root/permissions", $$$"""{"value":[{{{ReadBySales}}}]}""")
            .Get("drives/d1/items/root/children", $$$"""{"value":[{"id":"plans","name":"Plans","folder":{}},{"id":"budget","name":"budget.xlsx","webUrl":"{{{Site}}}/budget.xlsx"}]}""")
            .Get("drives/d1/items/plans/children", """{"value":[{"id":"draft","name":"draft.docx"}]}""");
        tenant.Items["plans"] = Tenant.Permissions(ReadBySales, EditByJane);
        tenant.Items["budget"] = Tenant.Permissions(ReadBySales);
        tenant.Items["draft"] = Tenant.Permissions(EditByJane.Replace("\"id\":\"pJane\"", "\"id\":\"pJane\",\"inheritedFrom\":{\"id\":\"plans\"}"));

        var (result, found, progress) = await tenant.SearchAsync();

        Assert.Equal(
            new[]
            {
                ("Library", "Documents", "Read", "Entra group 'Sales'"),
                ("Folder", "Documents/Plans", "Edit", "Direct\r\nAlso inherited from 'Documents'"),
                ("File", "Documents/budget.xlsx", "Read", "Inherited from 'Documents'\r\nEntra group 'Sales'"),
                ("File", "Documents/Plans/draft.docx", "Edit", "Inherited from 'Documents/Plans'\r\nDirect"),
            },
            found.Select(f => (f.Type, f.Path, f.Access, f.Via.ReplaceLineEndings("\r\n"))));
        Assert.Equal($"{Site}/budget.xlsx", found[2].Url);
        Assert.Equal(string.Empty, found[3].Url);

        Assert.Equal(1, result.SitesTotal);
        Assert.Equal(1, result.SitesDone);
        Assert.Equal(3, result.ItemsChecked);
        Assert.Equal(4, result.Found);
        Assert.False(result.Stopped);
        Assert.Empty(result.Failures);
        Assert.Equal(new SharePointScanProgress(1, 1, 3), progress[^1]);
    }

    [Fact]
    public async Task Inherited_items_can_be_left_out()
    {
        var tenant = new Tenant();
        tenant.Graph
            .Get("drives/d1/items/root/permissions", $$$"""{"value":[{{{ReadBySales}}}]}""")
            .Get("drives/d1/items/root/children", """{"value":[{"id":"plans","name":"Plans","folder":{}},{"id":"budget","name":"budget.xlsx"}]}""");
        tenant.Items["plans"] = Tenant.Permissions(ReadBySales, EditByJane);
        tenant.Items["budget"] = Tenant.Permissions(ReadBySales);

        var (_, found, _) = await tenant.SearchAsync(inherited: false);

        Assert.Equal(new[] { "Documents", "Documents/Plans" }, found.Select(f => f.Path));
    }

    [Fact]
    public async Task A_folder_without_access_passes_none_down()
    {
        var tenant = new Tenant();
        tenant.Graph
            .Get("drives/d1/items/root/children", """{"value":[{"id":"private","name":"Private","folder":{}}]}""")
            .Get("drives/d1/items/private/children", """{"value":[{"id":"secret","name":"secret.txt"}]}""");
        tenant.Items["private"] = Tenant.Permissions("""{"id":"pBob","roles":["owner"],"grantedToV2":{"user":{"id":"bob"}}}""");
        tenant.Items["secret"] = Tenant.Permissions("""{"id":"pBob","roles":["owner"],"grantedToV2":{"user":{"id":"bob"}}}""", EditByJane);

        var (result, found, _) = await tenant.SearchAsync();

        var item = Assert.Single(found);
        Assert.Equal("Documents/Private/secret.txt", item.Path);
        Assert.Equal("Direct", item.Via);
        Assert.Equal(2, result.ItemsChecked);
    }

    [Fact]
    public async Task Sharing_links_are_described()
    {
        var tenant = new Tenant();
        tenant.Graph.Get("drives/d1/items/root/children", """
            {"value":[{"id":"anyone","name":"anyone.txt"},{"id":"org","name":"org.txt"},{"id":"people","name":"people.txt"},{"id":"group","name":"group.txt"},{"id":"other","name":"other.txt"}]}
            """);
        tenant.Items["anyone"] = Tenant.Permissions("""{"id":"l1","roles":["read"],"link":{"scope":"anonymous","type":"view"}}""");
        tenant.Items["org"] = Tenant.Permissions("""{"id":"l2","link":{"scope":"organization","type":"edit"}}""");
        tenant.Items["people"] = Tenant.Permissions("""{"id":"l3","roles":["write"],"link":{"scope":"users","type":"edit"},"grantedToIdentitiesV2":[{"user":{"email":"JANE.DOE@contoso.com"}}]}""");
        tenant.Items["group"] = Tenant.Permissions("""{"id":"l4","roles":["read"],"link":{"scope":"users","type":"view"},"grantedToIdentitiesV2":[{"group":{"id":"g1"}},{"user":{"id":"bob"}}]}""");
        tenant.Items["other"] = Tenant.Permissions("""{"id":"l5","roles":["read"],"link":{"scope":"users","type":"view"},"grantedToIdentitiesV2":[{"user":{"id":"bob"}}]}""");

        var (_, found, _) = await tenant.SearchAsync();

        Assert.Equal(
            new[]
            {
                ("anyone.txt", "Read", "Sharing link for anyone"),
                ("org.txt", "Edit", "Sharing link for the whole organization"),
                ("people.txt", "Edit", "Sharing link for specific people"),
                ("group.txt", "Read", "Sharing link via Entra group 'Sales'"),
            },
            found.Select(f => (f.Path.Split('/')[^1], f.Access, f.Via)));
    }

    [Fact]
    public async Task Guests_do_not_get_organization_links_or_everyone_except_external_users()
    {
        var tenant = new Tenant();
        tenant.Graph
            .Get("users/jane@contoso.com?", Jane.Replace("Member", "Guest"))
            .Get($"{Site}/_api/web/siteusers", """{"value":[{"LoginName":"c:0-.f|rolemanager|spo-grid-all-users/abc"}]}""")
            .Get("drives/d1/items/root/permissions", """
                {"value":[{"id":"l2","roles":["read"],"link":{"scope":"organization","type":"view"}},
                          {"id":"l1","roles":["read"],"link":{"scope":"anonymous","type":"view"}}]}
                """);

        var (result, found, _) = await tenant.SearchAsync();

        Assert.True(result.User!.IsGuest);
        var library = Assert.Single(found);
        Assert.Equal("Sharing link for anyone", library.Via);
    }

    [Fact]
    public async Task Access_levels_are_named_and_the_strongest_wins()
    {
        var tenant = new Tenant();
        tenant.Graph.Get("drives/d1/items/root/children", """
            {"value":[{"id":"limited","name":"limited.txt"},{"id":"full","name":"full.txt"},{"id":"custom","name":"custom.txt"},{"id":"none","name":"none.txt"},{"id":"view","name":"view.txt"}]}
            """);
        tenant.Items["limited"] = Tenant.Permissions("""{"id":"a","roles":["SP.Limited Access"],"grantedToV2":{"user":{"id":"u1"}}}""");
        tenant.Items["full"] = Tenant.Permissions(
            """{"id":"b","roles":["read"],"grantedToV2":{"user":{"id":"u1"}}}""",
            """{"id":"c","roles":["SP.Full Control"],"grantedToV2":{"group":{"id":"g1"}}}""");
        tenant.Items["custom"] = Tenant.Permissions("""{"id":"d","roles":["Approve"],"grantedToV2":{"user":{"id":"u1"}}}""");
        tenant.Items["none"] = Tenant.Permissions("""{"id":"e","grantedToV2":{"user":{"id":"u1"}}}""");
        tenant.Items["view"] = Tenant.Permissions("""{"id":"f","roles":["SP.View Only","sp.contribute"],"invitation":{"email":"jane@contoso.com"}}""");

        var (_, found, _) = await tenant.SearchAsync();

        Assert.Equal(
            new[]
            {
                ("full.txt", "Full control", "Direct\r\nEntra group 'Sales'"),
                ("custom.txt", "Approve", "Direct"),
                ("none.txt", "Unknown", "Direct"),
                ("view.txt", "Edit", "Direct"),
            },
            found.Select(f => (f.Path.Split('/')[^1], f.Access, f.Via.ReplaceLineEndings("\r\n"))));
    }

    [Fact]
    public async Task SharePoint_group_members_are_read_once_per_site_and_group()
    {
        var tenant = new Tenant();
        tenant.Graph
            .Get($"{Site}/_api/web/sitegroups/getbyid(5)/users", """{"value":[{"LoginName":"c:0o.c|federateddirectoryclaimprovider|g1"}]}""")
            .Get($"{Site}/_api/web/sitegroups/getbyname('Owners O''Neil')/users", """{"value":[{"LoginName":"i:0#.f|membership|jane@contoso.com"}]}""")
            .Get("drives/d1/items/root/permissions", """
                {"value":[{"id":"m","roles":["sp.edit"],"grantedToV2":{"siteGroup":{"id":"5","displayName":"Marketing Members"}}},
                          {"id":"o","roles":["owner"],"grantedToV2":{"siteGroup":{"displayName":"Owners O'Neil"}}}]}
                """)
            .Get("drives/d1/items/root/children", """{"value":[{"id":"a","name":"a.txt"},{"id":"b","name":"b.txt"}]}""");
        const string Members = """{"id":"m2","roles":["read"],"grantedToV2":{"siteGroup":{"id":"5","displayName":"Marketing Members"}}}""";
        tenant.Items["a"] = Tenant.Permissions(Members);
        tenant.Items["b"] = Tenant.Permissions(Members);

        var (_, found, _) = await tenant.SearchAsync();

        Assert.Equal("Full control", found[0].Access);
        Assert.Equal("SharePoint group 'Marketing Members' via Entra group 'Sales'\r\nSharePoint group 'Owners O'Neil'", found[0].Via.ReplaceLineEndings("\r\n"));
        Assert.All(found.Skip(1), f => Assert.Equal("SharePoint group 'Marketing Members' via Entra group 'Sales'", f.Via));
        Assert.Single(tenant.Graph.Requests, r => r.Url.Contains("getbyid(5)", StringComparison.Ordinal));
        Assert.All(tenant.Graph.Requests.Where(r => r.Url.Contains("/_api/", StringComparison.Ordinal)), r =>
        {
            Assert.Equal("Bearer token-for-https://contoso.sharepoint.com", r.Authorization);
            Assert.Contains("odata=nometadata", r.Accept, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Graph_and_SharePoint_get_their_own_tokens()
    {
        var tenant = new Tenant();

        await tenant.SearchAsync();

        Assert.Equal(new[] { "https://contoso.sharepoint.com", "https://graph.microsoft.com" }, tenant.TokenResources.Distinct().Order());
        Assert.All(tenant.Graph.Requests.Where(r => r.Url.StartsWith(Graph, StringComparison.Ordinal)),
            r => Assert.Equal("Bearer token-for-https://graph.microsoft.com", r.Authorization));
    }

    [Fact]
    public async Task OneDrive_is_skipped_unless_asked_for()
    {
        var without = new Tenant();
        var (skipped, _, _) = await without.SearchAsync(oneDrive: false);
        var with = new Tenant();
        var (included, _, _) = await with.SearchAsync(oneDrive: true);

        Assert.Equal(1, skipped.SitesTotal);
        Assert.DoesNotContain(without.Graph.Requests, r => r.Url.Contains("contoso-my", StringComparison.Ordinal));
        Assert.Equal(2, included.SitesTotal);
        Assert.Equal(2, included.SitesDone);
        Assert.Contains(with.Graph.Requests, r => r.Url.StartsWith(OneDrive, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_person_is_found_by_mail_or_alias_when_not_by_upn()
    {
        var tenant = new Tenant();
        tenant.Graph
            .On(r => r.Url.Contains("users/jd@contoso.com?", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "Not found"))
            .Get("users?$filter=mail eq 'jd@contoso.com'", Empty)
            .Get("users?$count=true&$filter=proxyAddresses/any(p:p eq 'smtp:jd@contoso.com')", $$$"""{"value":[{{{Jane}}}]}""");

        var (result, _, _) = await tenant.SearchAsync("JD@contoso.com".ToLowerInvariant());

        Assert.Equal("u1", result.User!.Id);
        Assert.Equal("eventual", tenant.Graph.Requests.Single(r => r.Url.Contains("proxyAddresses", StringComparison.Ordinal)).ConsistencyLevel);
    }

    [Fact]
    public async Task An_unknown_person_ends_the_search_at_once()
    {
        var tenant = new Tenant();
        tenant.Graph
            .On(r => r.Url.Contains("users/nobody@contoso.com?", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "Not found"))
            .Get("users?", Empty);

        var (result, found, _) = await tenant.SearchAsync("  nobody@contoso.com ");

        Assert.Null(result.User);
        Assert.Empty(found);
        Assert.DoesNotContain(tenant.Graph.Requests, r => r.Url.Contains("getAllSites", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_address_shared_by_two_people_asks_for_the_upn()
    {
        var tenant = new Tenant();
        tenant.Graph
            .On(r => r.Url.Contains("users/shared@contoso.com?", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.BadRequest, "Bad request"))
            .Get("users?$filter=mail eq", $$$"""{"value":[{{{Jane}}},{{{Jane.Replace("u1", "u9")}}}]}""");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => tenant.SearchAsync("shared@contoso.com"));

        Assert.Contains("UPN", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_nesting_information_groups_are_still_matched()
    {
        var tenant = new Tenant();
        tenant.Graph
            .On(r => r.Url.Contains("groups/g1/memberOf", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Denied"))
            .Get("drives/d1/items/root/permissions", $$$"""{"value":[{{{ReadByAllStaff}}}]}""");

        var (_, found, _) = await tenant.SearchAsync();

        Assert.Equal("Entra group 'All Staff'", Assert.Single(found).Via);
    }

    [Fact]
    public async Task Owners_of_microsoft_365_groups_are_matched()
    {
        var tenant = new Tenant();
        tenant.Graph.Get($"{Site}/_api/web/siteusers", """{"value":[{"LoginName":"c:0o.c|federateddirectoryclaimprovider|team_o"}]}""");

        var (_, found, _) = await tenant.SearchAsync();

        Assert.Equal("Owner of Entra group 'Team'", Assert.Single(found).Via);
    }

    [Fact]
    public async Task Parts_that_cannot_be_read_are_reported_and_the_scan_goes_on()
    {
        var tenant = new Tenant();
        tenant.Graph
            .On(r => r.Url.StartsWith($"{Site}/_api/web/siteusers", StringComparison.Ordinal), _ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("") };
                response.Headers.Add("x-ms-diagnostics", "3001000;reason=\"There has been an error authenticating the request.\"");
                return response;
            })
            .On(r => r.Url.Contains("sitegroups/getbyid(7)", StringComparison.Ordinal),
                _ => FakeGraph.Json("""{"odata.error":{"code":"-2147024891","message":{"lang":"en-US","value":"Access denied."}}}""", HttpStatusCode.Forbidden))
            .Get("drives/d1/items/root/permissions", """{"value":[{"id":"h","roles":["read"],"grantedToV2":{"siteGroup":{"id":"7","displayName":"Hidden"}}}]}""")
            .Get("drives/d1/items/root/children", """{"value":[{"id":"gone","name":"gone.txt"},{"id":"broken","name":"broken.txt"},{"id":"ok","name":"ok.txt"}]}""");
        tenant.Items["gone"] = (404, """{"error":{"message":"Item not found"}}""");
        tenant.Items["broken"] = (500, """{"error":{"message":"Boom"}}""");
        tenant.Items["ok"] = Tenant.Permissions(EditByJane);

        var (result, found, _) = await tenant.SearchAsync();

        Assert.Equal("Documents/ok.txt", Assert.Single(found).Path);
        Assert.Equal(
            new[]
            {
                "Marketing: members of SharePoint group 'Hidden' could not be read: 403 Access denied.",
                "Marketing / Documents/broken.txt: permissions could not be read: 500 Boom",
                "Marketing: site admins could not be read: 401 3001000;reason=\"There has been an error authenticating the request.\"",
            }.Order(),
            result.Failures.Order());
    }

    [Fact]
    public async Task A_library_list_that_cannot_be_read_is_reported()
    {
        var tenant = new Tenant();
        tenant.Graph.On(r => r.Url.Contains("sites/s1/drives", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Access denied"));

        var (result, _, _) = await tenant.SearchAsync();

        Assert.Equal("Marketing: libraries could not be listed: 403 Access denied", Assert.Single(result.Failures));
    }

    [Fact]
    public async Task A_next_page_on_another_host_is_not_followed()
    {
        var tenant = new Tenant();
        tenant.Graph.Get("drives/d1/items/root/children", """{"value":[],"@odata.nextLink":"https://attacker.example/children?page=2"}""");

        var (result, _, _) = await tenant.SearchAsync();

        Assert.Equal("Marketing / Documents: The server returned a next page on another host.", Assert.Single(result.Failures));
        Assert.DoesNotContain(tenant.Graph.Requests, r => r.Url.Contains("attacker", StringComparison.Ordinal));
    }

    [Fact]
    public async Task All_pages_of_children_and_permissions_are_read()
    {
        var tenant = new Tenant();
        tenant.Graph
            .Get("drives/d1/items/root/children?page=2", """{"value":[{"id":"second","name":"second.txt"}]}""")
            .Get("drives/d1/items/root/children", $$$"""{"value":[{"id":"first","name":"first.txt"}],"@odata.nextLink":"{{{Graph}}}drives/d1/items/root/children?page=2"}""")
            .Get("drives/d1/items/first/permissions?page=2", $$$"""{"value":[{{{EditByJane}}}]}""");
        tenant.Items["first"] = (200, $$$"""{"value":[],"@odata.nextLink":"{{{Graph}}}drives/d1/items/first/permissions?page=2"}""");
        tenant.Items["second"] = Tenant.Permissions(EditByJane);

        var (result, found, _) = await tenant.SearchAsync();

        Assert.Equal(new[] { "Documents/first.txt", "Documents/second.txt" }, found.Select(f => f.Path));
        Assert.Equal(2, result.ItemsChecked);
    }

    [Fact]
    public async Task Throttled_batch_items_are_retried()
    {
        var tenant = new Tenant();
        var attempts = 0;
        tenant.Graph
            .Get("drives/d1/items/root/children", """{"value":[{"id":"busy","name":"busy.txt"}]}""")
            .On(r => r.Method == HttpMethod.Post && r.Url.EndsWith("$batch", StringComparison.Ordinal), _ =>
                Interlocked.Increment(ref attempts) == 1
                    ? FakeGraph.Json("""{"responses":[{"id":"0","status":429,"headers":{"Retry-After":"1"},"body":{}}]}""")
                    : FakeGraph.Json($$$"""{"responses":[{"id":"0","status":200,"body":{"value":[{{{EditByJane}}}]}}]}"""));

        var (_, found, _) = await tenant.SearchAsync();

        Assert.Equal("Documents/busy.txt", Assert.Single(found).Path);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task Stopping_ends_the_scan_and_keeps_what_was_found()
    {
        // Stop is pressed while the library's contents are being read, after the library itself was found.
        using var stop = new CancellationTokenSource();
        var tenant = new Tenant();
        tenant.Graph
            .Get("drives/d1/items/root/permissions", $$$"""{"value":[{{{ReadBySales}}}]}""")
            .On(r => r.Url.Contains("drives/d1/items/root/children", StringComparison.Ordinal), _ =>
            {
                stop.Cancel();
                return FakeGraph.Json("""{"value":[{"id":"never","name":"never.txt"}]}""");
            });

        var (result, found, _) = await tenant.SearchAsync(ct: stop.Token);

        Assert.True(result.Stopped);
        Assert.Equal("Documents", Assert.Single(found).Path);
        Assert.Equal(1, result.Found);
        Assert.Equal(1, result.SitesTotal);
        Assert.Equal(0, result.ItemsChecked);
        // Stopping is not a failure.
        Assert.Empty(result.Failures);
        Assert.DoesNotContain(tenant.Graph.Requests, r => r.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task The_batch_request_asks_for_each_item_with_get()
    {
        var tenant = new Tenant();
        tenant.Graph.Get("drives/d1/items/root/children", """{"value":[{"id":"a b","name":"a.txt"},{"id":"c/d","name":"c.txt"}]}""");

        await tenant.SearchAsync();

        var batch = Assert.Single(tenant.Graph.Requests, r => r.Method == HttpMethod.Post);
        using var body = JsonDocument.Parse(batch.Body!);
        Assert.Equal(
            new[] { ("0", "/drives/d1/items/a%20b/permissions"), ("1", "/drives/d1/items/c%2Fd/permissions") },
            body.RootElement.GetProperty("requests").EnumerateArray().Select(r => (r.GetProperty("id").GetString()!, r.GetProperty("url").GetString()!)));
    }
}
