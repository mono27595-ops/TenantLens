using System.Collections.Generic;
using System.Text.Json;
using TenantLens.Services;
using Xunit;

namespace TenantLens.Tests;

public class AccessMatcherTests
{
    private static readonly DirectoryUser Jane = new("u1", "Jane Doe", "jane@contoso.com", "jane.doe@contoso.com", IsGuest: false);
    private static readonly DirectoryUser Guest = new("u2", "Guest", "guest_fabrikam.com#EXT#@contoso.onmicrosoft.com", "guest@fabrikam.com", IsGuest: true);

    private static AccessMatcher Matcher(DirectoryUser? user = null) => new(
        user ?? Jane,
        new Dictionary<string, string> { ["g1"] = "Sales", ["g2"] = "All Staff", ["m365"] = "Project X" },
        new Dictionary<string, string> { ["team"] = "Team Site Owners" },
        new Dictionary<string, List<string>> { ["g2"] = new() { "Sales" } });

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("i:0#.f|membership|bob@contoso.com")]
    [InlineData("c:0t.c|tenant|not-my-group")]
    [InlineData("c:0o.c|federateddirectoryclaimprovider|not-my-group")]
    [InlineData("c:0o.c|federateddirectoryclaimprovider|g1_o")]
    [InlineData("SHAREPOINT\\system")]
    public void MatchLogin_returns_null_when_the_claim_is_not_the_user(string? login) =>
        Assert.Null(Matcher().MatchLogin(login));

    [Theory]
    [InlineData("i:0#.f|membership|jane@contoso.com")]
    [InlineData("i:0#.f|membership|JANE.DOE@CONTOSO.COM")]
    public void MatchLogin_matches_the_user_by_upn_or_mail(string login) =>
        Assert.Equal(AccessMatcher.Direct, Matcher().MatchLogin(login));

    [Fact]
    public void MatchLogin_matches_security_groups_and_shows_nesting()
    {
        var matcher = Matcher();
        Assert.Equal("Entra group 'Sales'", matcher.MatchLogin("c:0t.c|tenant|g1"));
        Assert.Equal("Entra group 'All Staff' (member through 'Sales')", matcher.MatchLogin("c:0t.c|tenant|G2"));
    }

    [Fact]
    public void MatchLogin_matches_microsoft_365_group_members_and_owners()
    {
        var matcher = Matcher();
        Assert.Equal("Entra group 'Project X'", matcher.MatchLogin("c:0o.c|federateddirectoryclaimprovider|m365"));
        Assert.Equal("Owner of Entra group 'Team Site Owners'", matcher.MatchLogin("c:0o.c|federateddirectoryclaimprovider|team_o"));
    }

    [Fact]
    public void MatchLogin_gives_everyone_except_external_users_only_to_members()
    {
        const string Login = "c:0-.f|rolemanager|spo-grid-all-users/0c1a2b3c-4d5e-6f70-8192-a3b4c5d6e7f8";
        Assert.Equal("Everyone except external users", Matcher().MatchLogin(Login));
        Assert.Null(Matcher(Guest).MatchLogin(Login));
    }

    [Fact]
    public void MatchLogin_gives_everyone_to_guests_too()
    {
        Assert.Equal("Everyone", Matcher().MatchLogin("c:0(.s|true"));
        Assert.Equal("Everyone", Matcher(Guest).MatchLogin("c:0(.s|true"));
    }

    [Fact]
    public void MatchIdentitySet_matches_the_user_by_id_or_email()
    {
        var matcher = Matcher();
        Assert.Equal(AccessMatcher.Direct, matcher.MatchIdentitySet(Json("""{"user":{"id":"U1"}}""")));
        Assert.Equal(AccessMatcher.Direct, matcher.MatchIdentitySet(Json("""{"user":{"id":"other","email":"jane.doe@contoso.com"}}""")));
        Assert.Null(matcher.MatchIdentitySet(Json("""{"user":{"id":"other","email":"bob@contoso.com"}}""")));
    }

    [Fact]
    public void MatchIdentitySet_matches_groups_and_site_users()
    {
        var matcher = Matcher();
        Assert.Equal("Entra group 'Sales'", matcher.MatchIdentitySet(Json("""{"group":{"id":"g1","displayName":"Sales"}}""")));
        Assert.Null(matcher.MatchIdentitySet(Json("""{"group":{"id":"other"}}""")));
        Assert.Equal(AccessMatcher.Direct, matcher.MatchIdentitySet(Json("""{"siteUser":{"loginName":"i:0#.f|membership|jane@contoso.com"}}""")));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"user":"not an object"}""")]
    [InlineData("""{"group":{"displayName":"no id"}}""")]
    [InlineData("""[]""")]
    public void MatchIdentitySet_ignores_unknown_or_malformed_identities(string json) =>
        Assert.Null(Matcher().MatchIdentitySet(Json(json)));

    [Fact]
    public void IsUser_compares_upn_and_mail_without_case()
    {
        var matcher = Matcher();
        Assert.True(matcher.IsUser("JANE@contoso.com"));
        Assert.True(matcher.IsUser("jane.doe@contoso.com"));
        Assert.False(matcher.IsUser("bob@contoso.com"));
        Assert.False(matcher.IsUser(null));
        Assert.False(matcher.IsUser(string.Empty));
    }

    [Fact]
    public void A_user_without_mail_is_matched_by_upn_only()
    {
        var matcher = new AccessMatcher(Jane with { Mail = null }, new Dictionary<string, string>(), new Dictionary<string, string>());
        Assert.True(matcher.IsUser("jane@contoso.com"));
        Assert.False(matcher.IsUser("jane.doe@contoso.com"));
        Assert.Equal("Everyone except external users", matcher.MatchLogin("c:0-.f|rolemanager|spo-grid-all-users/x"));
        Assert.False(matcher.IsGuest);
    }

    [Fact]
    public void Get_and_GetString_return_null_for_missing_or_wrong_kinds()
    {
        var item = Json("""{"name":"Plans","folder":{},"size":12}""");
        Assert.Equal("Plans", AccessMatcher.GetString(item, "name"));
        Assert.Null(AccessMatcher.GetString(item, "size"));
        Assert.Null(AccessMatcher.GetString(item, "missing"));
        Assert.NotNull(AccessMatcher.Get(item, "folder"));
        Assert.Null(AccessMatcher.Get(item, "name"));
        Assert.Null(AccessMatcher.Get(Json("[1]"), "folder"));
        Assert.Null(AccessMatcher.GetString(Json("\"text\""), "name"));
    }
}
