using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using TenantLens.Services;
using TenantLens.Tests.Fakes;
using Xunit;

namespace TenantLens.Tests;

public class IntuneAssignmentServiceTests
{
    private const string Beta = "https://graph.microsoft.com/beta/";
    private const string GroupId = "0c1a2b3c-4d5e-6f70-8192-a3b4c5d6e7f8";
    private const string Empty = """{"value":[]}""";
    private const string PilotByName = "groups?$filter=displayName eq 'SG-Pilot'";
    private const string PilotGroup = $$$"""{"value":[{"id":"{{{GroupId}}}","displayName":"SG-Pilot"}]}""";

    private static (IntuneAssignmentService Service, FakeGraph Graph) Create(Action<FakeGraph> routes)
    {
        var graph = new FakeGraph();
        routes(graph);
        // Every other Intune area and group query: nothing found.
        graph.Get(Beta, Empty);
        return (new IntuneAssignmentService(() => Task.FromResult("token-123"), graph.Client()), graph);
    }

    private static string Assigned(string target, string extra = "") =>
        $$$"""{"target":{"@odata.type":"#microsoft.graph.{{{target}}}","groupId":"{{{GroupId}}}"{{{extra}}}}}""";

    [Fact]
    public async Task Lists_items_directly_assigned_to_the_group()
    {
        var (service, _) = Create(g => g
            .Get(PilotByName, PilotGroup)
            .Get("deviceAppManagement/mobileApps?$expand=assignments", $$$"""
                {"value":[
                  {"id":"app1","displayName":"Company Portal","assignments":[{"intent":"required",{{{Assigned("groupAssignmentTarget")[1..]}}}]},
                  {"id":"app2","displayName":"Other app","assignments":[{"intent":"available","target":{"groupId":"someone-else"}}]}
                ]}
                """)
            .Get("deviceManagement/configurationPolicies?$expand=assignments", $$$"""
                {"value":[{"id":"cp1","name":"Baseline","assignments":[{{{Assigned("exclusionGroupAssignmentTarget", ",\"deviceAndAppManagementAssignmentFilterType\":\"include\"")}}}]}]}
                """));

        var result = await service.SearchAsync("SG-Pilot");

        Assert.Equal("SG-Pilot", Assert.Single(result.Groups).DisplayName);
        Assert.False(result.NameDiffers);
        Assert.Empty(result.Failures);
        Assert.Equal(2, result.Items.Count);

        var app = result.Items.Single(i => i.Category == "App");
        Assert.Equal("Company Portal", app.Name);
        Assert.Equal("app1", app.ObjectId);
        Assert.Equal("Included · Required", app.Assignment);
        Assert.Equal("SG-Pilot", app.GroupName);

        var policy = result.Items.Single(i => i.Category == "Settings catalog / security");
        Assert.Equal("Baseline", policy.Name);
        Assert.Equal("Excluded · include filter", policy.Assignment);
    }

    [Theory]
    [InlineData("available", "Included · Available")]
    [InlineData("uninstall", "Included · Uninstall")]
    [InlineData("availableWithoutEnrollment", "Included · Available without enrollment")]
    [InlineData("newIntent", "Included · newIntent")]
    public async Task App_intents_are_described(string intent, string expected)
    {
        var (service, _) = Create(g => g
            .Get(PilotByName, PilotGroup)
            .Get("deviceAppManagement/mobileApps?$expand=assignments", $$$"""
                {"value":[{"id":"a","displayName":"App","assignments":[{"intent":"{{{intent}}}",{{{Assigned("groupAssignmentTarget", ",\"deviceAndAppManagementAssignmentFilterType\":\"exclude\"")[1..]}}}]}]}
                """));

        var item = Assert.Single((await service.SearchAsync("SG-Pilot")).Items);

        Assert.Equal(expected + " · exclude filter", item.Assignment);
    }

    [Fact]
    public async Task Items_are_sorted_by_category_and_name_and_unnamed_items_are_marked()
    {
        var (service, _) = Create(g => g
            .Get(PilotByName, PilotGroup)
            .Get("deviceManagement/deviceConfigurations?$expand=assignments", $$$"""
                {"value":[
                  {"id":"b","displayName":"b profile","assignments":[{{{Assigned("groupAssignmentTarget")}}}]},
                  {"id":"a","displayName":"A profile","assignments":[{{{Assigned("groupAssignmentTarget")}}}]}
                ]}
                """)
            .Get("deviceManagement/deviceCompliancePolicies?$expand=assignments", $$$"""
                {"value":[{"id":"c","assignments":[{{{Assigned("groupAssignmentTarget")}}}]}]}
                """));

        var items = (await service.SearchAsync("SG-Pilot")).Items;

        Assert.Equal(new[] { "(no name)", "A profile", "b profile" }, items.Select(i => i.Name));
        Assert.Equal(new[] { "Compliance policy", "Configuration profile", "Configuration profile" }, items.Select(i => i.Category));
    }

    [Fact]
    public async Task An_object_id_reads_the_group_itself()
    {
        var (service, graph) = Create(g => g
            .Get($"groups/{GroupId}?$select=id,displayName", $$$"""{"id":"{{{GroupId}}}","displayName":"SG-Pilot"}"""));

        var result = await service.SearchAsync("{" + GroupId.ToUpperInvariant() + "}");

        Assert.Equal(GroupId, Assert.Single(result.Groups).Id);
        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("displayName eq", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unknown_object_id_finds_nothing_and_reads_no_areas()
    {
        var (service, graph) = Create(g => g
            .On(r => r.Url.Contains($"groups/{GroupId}", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "Not found")));

        var result = await service.SearchAsync(GroupId);

        Assert.Empty(result.Groups);
        Assert.Empty(result.Items);
        Assert.Empty(result.Suggestions);
        Assert.Single(graph.Requests);
    }

    [Fact]
    public async Task A_name_that_differs_only_in_dashes_spaces_or_case_still_finds_the_group()
    {
        var (service, _) = Create(g => g
            .Get("startswith(displayName,'sg – pilot')", $$$"""{"value":[{"id":"{{{GroupId}}}","displayName":"SG-Pilot"}]}"""));

        var result = await service.SearchAsync("sg – pilot ");

        Assert.Equal("SG-Pilot", Assert.Single(result.Groups).DisplayName);
        Assert.True(result.NameDiffers);
        Assert.Empty(result.Suggestions);
    }

    [Fact]
    public async Task Without_a_match_similar_names_are_suggested()
    {
        var (service, graph) = Create(g => g
            .Get("startswith(displayName,'SG-Pilo')", """{"value":[{"id":"1","displayName":"SG-Pilot-EU"},{"id":"2","displayName":"SG-Pilot-US"}]}""")
            .Get("$search=\"displayName:SG Pilo\"", """
                {"value":[{"id":"2","displayName":"SG-Pilot-US"},{"id":"3","displayName":"sg-pilot-eu"},{"id":"4","displayName":"Pilot A"},
                          {"id":"5","displayName":"Pilot B"},{"id":"6","displayName":"Pilot C"},{"id":"","displayName":"No ID"}]}
                """));

        var result = await service.SearchAsync("SG-Pilo");

        Assert.Empty(result.Groups);
        Assert.Empty(result.Items);
        Assert.Equal(new[] { "SG-Pilot-EU", "SG-Pilot-US", "Pilot A", "Pilot B", "Pilot C" }, result.Suggestions);
        Assert.Equal("eventual", graph.Requests.Single(r => r.Url.Contains("$search", StringComparison.Ordinal)).ConsistencyLevel);
        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("$expand=assignments", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refused_search_only_means_fewer_suggestions()
    {
        var (service, _) = Create(g => g
            .Get("startswith(displayName,'SG-Pilo')", """{"value":[{"id":"1","displayName":"SG-Pilot-EU"}]}""")
            .On(r => r.Url.Contains("$search", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.BadRequest, "Search not supported")));

        var result = await service.SearchAsync("SG-Pilo");

        Assert.Equal(new[] { "SG-Pilot-EU" }, result.Suggestions);
    }

    [Fact]
    public async Task A_name_without_letters_or_digits_skips_the_search()
    {
        var (service, graph) = Create(_ => { });

        var result = await service.SearchAsync("--");

        Assert.Empty(result.Suggestions);
        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("$search", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Quotes_in_a_group_name_are_escaped()
    {
        var (service, graph) = Create(_ => { });

        await service.SearchAsync("O'Brien's group");

        Assert.Contains(graph.Requests, r => r.Url.Contains("displayName eq 'O''Brien''s group'", StringComparison.Ordinal));
        Assert.Contains(graph.Requests, r => r.Url.Contains("startswith(displayName,'O''Brien''s group')", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Areas_without_expand_support_are_read_per_object()
    {
        var (service, graph) = Create(g => g
            .Get(PilotByName, PilotGroup)
            .On(r => r.Url.Contains("deviceManagement/intents?$expand", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.BadRequest, "Expand not supported"))
            .Get("deviceManagement/intents/i/1/assignments", $$$"""{"value":[{{{Assigned("groupAssignmentTarget")}}}]}""")
            .Get("deviceManagement/intents", """{"value":[{"id":"i/1","displayName":"Legacy baseline"}]}"""));

        var result = await service.SearchAsync("SG-Pilot");

        var item = Assert.Single(result.Items);
        Assert.Equal("Endpoint security (legacy)", item.Category);
        Assert.Equal("Legacy baseline", item.Name);
        Assert.Empty(result.Failures);
        // The object ID is escaped in the URL, so it cannot change the path.
        Assert.Contains(graph.Requests, r => r.RawUrl.Contains("intents/i%2F1/assignments", StringComparison.Ordinal));
    }

    [Fact]
    public async Task All_pages_and_all_assignment_pages_are_read()
    {
        var (service, _) = Create(g => g
            .Get(PilotByName, PilotGroup)
            .Get("deviceManagement/deviceHealthScripts?$expand=assignments&page=2", $$$"""
                {"value":[{"id":"r2","displayName":"Second page","assignments":[{{{Assigned("groupAssignmentTarget")}}}]}]}
                """)
            .Get("deviceManagement/deviceHealthScripts/r1/assignments?page=2", $$$"""{"value":[{{{Assigned("groupAssignmentTarget")}}}]}""")
            .Get("deviceManagement/deviceHealthScripts?$expand=assignments", $$$"""
                {"value":[{"id":"r1","displayName":"First page","assignments":[],
                           "assignments@odata.nextLink":"{{{Beta}}}deviceManagement/deviceHealthScripts/r1/assignments?page=2"}],
                 "@odata.nextLink":"{{{Beta}}}deviceManagement/deviceHealthScripts?$expand=assignments&page=2"}
                """));

        var items = (await service.SearchAsync("SG-Pilot")).Items;

        Assert.Equal(new[] { "First page", "Second page" }, items.Select(i => i.Name));
    }

    [Fact]
    public async Task An_area_that_cannot_be_read_is_reported_and_the_others_are_still_listed()
    {
        var (service, _) = Create(g => g
            .Get(PilotByName, PilotGroup)
            .On(r => r.Url.Contains("deviceManagement/deviceManagementScripts", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Missing DeviceManagementScripts.Read.All"))
            .Get("deviceAppManagement/policySets?$expand=assignments", $$$"""{"value":[{"id":"p","displayName":"Set","assignments":[{{{Assigned("groupAssignmentTarget")}}}]}]}"""));

        var result = await service.SearchAsync("SG-Pilot");

        Assert.Equal("Set", Assert.Single(result.Items).Name);
        Assert.Equal("PowerShell script: 403 Missing DeviceManagementScripts.Read.All", Assert.Single(result.Failures));
    }

    [Fact]
    public async Task A_next_page_on_another_host_is_not_followed()
    {
        var (service, graph) = Create(g => g
            .Get(PilotByName, PilotGroup)
            .Get("deviceManagement/termsAndConditions?$expand=assignments", """
                {"value":[],"@odata.nextLink":"https://attacker.example/steal?page=2"}
                """));

        var result = await service.SearchAsync("SG-Pilot");

        Assert.Equal("Terms and conditions: The server returned a link to another host.", Assert.Single(result.Failures));
        Assert.DoesNotContain(graph.Requests, r => r.Url.Contains("attacker", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Throttled_requests_are_retried()
    {
        var (service, graph) = Create(g => g
            .Get(PilotByName, PilotGroup)
            .Sequence("deviceManagement/windowsAutopilotDeploymentProfiles",
                () => Throttled(HttpStatusCode.TooManyRequests),
                () => Throttled(HttpStatusCode.ServiceUnavailable),
                () => FakeGraph.Json($$$"""{"value":[{"id":"ap","displayName":"Autopilot","assignments":[{{{Assigned("groupAssignmentTarget")}}}]}]}""")));

        var result = await service.SearchAsync("SG-Pilot");

        Assert.Equal("Autopilot", Assert.Single(result.Items).Name);
        Assert.Equal(3, graph.Requests.Count(r => r.Url.Contains("windowsAutopilotDeploymentProfiles", StringComparison.Ordinal)));

        static HttpResponseMessage Throttled(HttpStatusCode status)
        {
            var response = FakeGraph.Error(status, "Slow down");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
            return response;
        }
    }

    [Fact]
    public async Task Long_or_missing_error_messages_are_handled()
    {
        var longMessage = new string('x', 300);
        var (service, _) = Create(g => g
            .Get(PilotByName, PilotGroup)
            .On(r => r.Url.Contains("deviceManagement/hardwareConfigurations", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.InternalServerError, longMessage))
            .On(r => r.Url.Contains("deviceManagement/deviceShellScripts", StringComparison.Ordinal), _ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<html>denied</html>") }));

        var failures = (await service.SearchAsync("SG-Pilot")).Failures;

        Assert.Contains("BIOS configuration: 500 " + new string('x', 200) + "…", failures);
        Assert.Contains("Shell script: 403", failures);
    }

    [Fact]
    public async Task Every_request_carries_the_token()
    {
        var (service, graph) = Create(g => g.Get(PilotByName, PilotGroup));

        await service.SearchAsync("SG-Pilot");

        Assert.True(graph.Requests.Count > 25);
        Assert.All(graph.Requests, r => Assert.Equal("Bearer token-123", r.Authorization));
        Assert.All(graph.Requests, r => Assert.StartsWith(Beta, r.Url, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SG-Pilot", "sg-pilot")]
    [InlineData(" SG – Pilot ", "sg-pilot")]
    [InlineData("SG—Pilot", "sg-pilot")]
    [InlineData("SG−Pilot", "sg-pilot")]
    [InlineData("SG\u200B-\uFEFFPilot", "sg-pilot")]
    [InlineData("ＳＧ-Ｐｉｌｏｔ", "sg-pilot")]
    public void NormalizeName_ignores_case_spaces_and_dash_differences(string name, string expected) =>
        Assert.Equal(expected, IntuneAssignmentService.NormalizeName(name));
}
