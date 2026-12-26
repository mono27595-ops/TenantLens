using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;
using static TenantLens.Services.AccessMatcher;

namespace TenantLens.Services;

public sealed record SharePointScanProgress(int SitesDone, int SitesTotal, int ItemsChecked);

public sealed class SharePointScanResult
{
    /// <summary>The person searched for, or null if no user has that address.</summary>
    public DirectoryUser? User { get; set; }
    public int SitesTotal { get; set; }
    public int SitesDone { get; set; }
    public int ItemsChecked { get; set; }
    public int Found { get; set; }
    public bool Stopped { get; set; }

    /// <summary>Sites, libraries or groups that could not be read, so the result may be incomplete.</summary>
    public List<string> Failures { get; } = new();
}

/// <summary>
/// Lists the SharePoint and OneDrive places a user can open: sites where they are an admin, and libraries, folders
/// and files whose own permissions include them directly, through an Entra group, a SharePoint group or a sharing link.
/// Microsoft Graph has no query for this, so every item's permissions are read.
/// </summary>
public sealed class SharePointAccessService
{
    private const string Graph = "https://graph.microsoft.com/v1.0/";
    private const string GraphResource = AppOnlyAuthService.GraphResource;
    private const int MaxParallelSites = 4;
    private const int BatchSize = 20;
    private const int MaxRetries = 8;

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(2) };

    private readonly HttpClient _http;
    private readonly Func<string, CancellationToken, Task<string>> _appToken;

    /// <param name="appToken">App token for a resource (Graph or a SharePoint host).</param>
    public SharePointAccessService(Func<string, CancellationToken, Task<string>> appToken, HttpClient? http = null)
    {
        _http = http ?? SharedHttp;
        _appToken = appToken;
    }

    private sealed class Scan
    {
        public required AccessMatcher Matcher { get; init; }
        public required IProgress<SharePointAccessItem> Found { get; init; }
        public required IProgress<SharePointScanProgress> Progress { get; init; }
        public required CancellationToken Token { get; init; }
        public bool IncludeInherited { get; init; }
        public ConcurrentQueue<string> Failures { get; } = new();
        public ConcurrentDictionary<string, Task<List<JsonElement>?>> SiteGroups { get; } = new();
        public int SitesTotal;
        public int SitesDone;
        public int ItemsChecked;
        public int FoundCount;

        public void ReportProgress() =>
            Progress.Report(new SharePointScanProgress(Volatile.Read(ref SitesDone), SitesTotal, Volatile.Read(ref ItemsChecked)));
    }

    private sealed record Site(string Name, string WebUrl);

    public async Task<SharePointScanResult> SearchAsync(
        string userText,
        bool includeOneDrive,
        bool includeInherited,
        IProgress<SharePointAccessItem> found,
        IProgress<SharePointScanProgress> progress,
        CancellationToken ct)
    {
        var result = new SharePointScanResult();
        var user = await FindUserAsync(userText.Trim(), ct);
        if (user is null)
        {
            return result;
        }

        result.User = user;
        var userPath = $"{Graph}users/{Uri.EscapeDataString(user.Id)}/";
        var memberOf = await GetGroupsAsync(userPath + "transitiveMemberOf?$select=id,displayName", ct);
        var directGroups = await GetGroupsAsync(userPath + "memberOf?$select=id,displayName", ct);
        var scan = new Scan
        {
            Matcher = new AccessMatcher(
                user,
                memberOf,
                await GetGroupsAsync(userPath + "ownedObjects?$select=id,displayName", ct),
                await GetNestingAsync(memberOf, directGroups, ct)),
            Found = found,
            Progress = progress,
            Token = ct,
            IncludeInherited = includeInherited
        };

        try
        {
            var sites = (await GetAllAsync(Graph + "sites/getAllSites?$select=id,displayName,name,webUrl", GraphToken(ct), ct))
                .Where(s => GetString(s, "id") is not null && Uri.TryCreate(GetString(s, "webUrl"), UriKind.Absolute, out _))
                .Where(s => includeOneDrive || !IsOneDrive(GetString(s, "webUrl")!))
                .ToList();
            scan.SitesTotal = sites.Count;
            scan.ReportProgress();

            using var gate = new SemaphoreSlim(MaxParallelSites);
            await Task.WhenAll(sites.Select(async site =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    await ScanSiteAsync(scan, site);
                }
                finally
                {
                    gate.Release();
                    Interlocked.Increment(ref scan.SitesDone);
                    scan.ReportProgress();
                }
            }));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result.Stopped = true;
        }

        result.SitesTotal = scan.SitesTotal;
        result.SitesDone = scan.SitesDone;
        result.ItemsChecked = scan.ItemsChecked;
        result.Found = scan.FoundCount;
        result.Failures.AddRange(scan.Failures);
        return result;
    }

    private async Task<DirectoryUser?> FindUserAsync(string text, CancellationToken ct)
    {
        const string UserSelect = "$select=id,displayName,userPrincipalName,mail,userType";
        try
        {
            using var document = await SendAsync(HttpMethod.Get, $"{Graph}users/{Uri.EscapeDataString(text)}?{UserSelect}", GraphToken(ct), null, false, ct);
            return ToUser(document.RootElement);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            // Not a UPN. Try it as an email address or alias.
        }

        var address = text.Replace("'", "''");
        var lower = address.ToLowerInvariant();
        var users = await GetAllAsync($"{Graph}users?$filter={Uri.EscapeDataString($"mail eq '{address}'")}&{UserSelect}", GraphToken(ct), ct);
        if (users.Count == 0)
        {
            var filter = $"proxyAddresses/any(p:p eq 'smtp:{lower}') or proxyAddresses/any(p:p eq 'SMTP:{lower}')";
            users = await GetAllAsync($"{Graph}users?$count=true&$filter={Uri.EscapeDataString(filter)}&{UserSelect}", GraphToken(ct), ct, eventual: true);
        }

        return users.Count switch
        {
            0 => null,
            1 => ToUser(users[0]),
            _ => throw new InvalidOperationException($"{users.Count} users have this address. Search by their UPN instead.")
        };
    }

    private static DirectoryUser ToUser(JsonElement user) => new(
        GetString(user, "id") ?? throw new InvalidOperationException("The user has no ID."),
        GetString(user, "displayName") ?? "(no name)",
        GetString(user, "userPrincipalName") ?? string.Empty,
        GetString(user, "mail"),
        string.Equals(GetString(user, "userType"), "Guest", StringComparison.OrdinalIgnoreCase));

    private async Task<Dictionary<string, string>> GetGroupsAsync(string url, CancellationToken ct)
    {
        // These lists also contain directory roles and other objects; only groups can be given SharePoint access.
        var groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in await GetAllAsync(url, GraphToken(ct), ct))
        {
            if (GetString(item, "@odata.type") == "#microsoft.graph.group" && GetString(item, "id") is { } id)
            {
                groups[id] = GetString(item, "displayName") ?? id;
            }
        }

        return groups;
    }

    /// <summary>
    /// For each group the user is in only through other groups, the groups in between, starting with the one
    /// the user is a direct member of. Groups whose parents cannot be read are left out.
    /// </summary>
    private async Task<Dictionary<string, List<string>>> GetNestingAsync(
        Dictionary<string, string> memberOf, Dictionary<string, string> direct, CancellationToken ct)
    {
        var parents = new ConcurrentDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (memberOf.Count > direct.Count)
        {
            using var gate = new SemaphoreSlim(8);
            await Task.WhenAll(memberOf.Keys.Select(async id =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var groups = await GetGroupsAsync($"{Graph}groups/{Uri.EscapeDataString(id)}/memberOf?$select=id,displayName", ct);
                    parents[id] = groups.Keys.Where(memberOf.ContainsKey).ToList();
                }
                catch (Exception ex) when (IsReadFailure(ex, ct))
                {
                    // Without it the group is still shown, only without the groups in between.
                }
                finally
                {
                    gate.Release();
                }
            }));
        }

        // Walk up from the direct groups, so each group gets the shortest chain.
        var chains = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        foreach (var id in direct.Keys.Where(memberOf.ContainsKey))
        {
            chains[id] = new List<string>();
            queue.Enqueue(id);
        }
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            foreach (var parent in parents.TryGetValue(id, out var list) ? list : new List<string>())
            {
                if (!chains.ContainsKey(parent))
                {
                    chains[parent] = new List<string>(chains[id]) { memberOf[id] };
                    queue.Enqueue(parent);
                }
            }
        }

        return chains.Where(c => c.Value.Count > 0).ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);
    }

    private async Task ScanSiteAsync(Scan scan, JsonElement siteJson)
    {
        var ct = scan.Token;
        var webUrl = GetString(siteJson, "webUrl")!.TrimEnd('/');
        var site = new Site(GetString(siteJson, "displayName") ?? GetString(siteJson, "name") ?? webUrl, webUrl);

        try
        {
            var admins = await GetAllAsync($"{webUrl}/_api/web/siteusers?$filter=IsSiteAdmin%20eq%20true&$select=LoginName", SharePointToken(webUrl, ct), ct);
            var reasons = admins.Select(a => scan.Matcher.MatchLogin(GetString(a, "LoginName"))).OfType<string>().Distinct().ToList();
            if (reasons.Count > 0)
            {
                Report(scan, "Site", site, "(entire site)", webUrl, "Site admin", reasons);
            }
        }
        catch (Exception ex) when (IsReadFailure(ex, ct))
        {
            scan.Failures.Enqueue($"{site.Name}: site admins could not be read: {ex.Message}");
        }

        List<JsonElement> drives;
        try
        {
            drives = await GetAllAsync($"{Graph}sites/{GetString(siteJson, "id")}/drives?$select=id,name,webUrl", GraphToken(ct), ct);
        }
        catch (Exception ex) when (IsReadFailure(ex, ct))
        {
            scan.Failures.Enqueue($"{site.Name}: libraries could not be listed: {ex.Message}");
            return;
        }

        foreach (var drive in drives)
        {
            var name = GetString(drive, "name") ?? "(library)";
            try
            {
                await ScanDriveAsync(scan, site, drive, name);
            }
            catch (Exception ex) when (IsReadFailure(ex, ct))
            {
                scan.Failures.Enqueue($"{site.Name} / {name}: {ex.Message}");
            }
        }
    }

    private async Task ScanDriveAsync(Scan scan, Site site, JsonElement drive, string driveName)
    {
        var ct = scan.Token;
        var driveId = Uri.EscapeDataString(GetString(drive, "id") ?? throw new InvalidOperationException("The library has no ID."));
        var token = GraphToken(ct);

        string rootId;
        using (var root = await SendAsync(HttpMethod.Get, $"{Graph}drives/{driveId}/root?$select=id", token, null, false, ct))
        {
            rootId = GetString(root.RootElement, "id") ?? throw new InvalidOperationException("The library has no root folder.");
        }

        // The library's permissions, usually the same as the site's. Everything in it inherits them
        // unless it has its own.
        var rootPermissions = await GetAllAsync($"{Graph}drives/{driveId}/items/{Uri.EscapeDataString(rootId)}/permissions", token, ct);
        var rootMatch = await MatchAsync(scan, site, rootPermissions);
        if (rootMatch is not null)
        {
            Report(scan, "Library", site, driveName, GetString(drive, "webUrl") ?? site.WebUrl, rootMatch.Access, rootMatch.Via);
        }

        // Source: where the access that a folder passes down to its contents comes from, or null if it gives none.
        var folders = new Queue<(string Id, string Path, HashSet<string> PermissionIds, string? Source)>();
        folders.Enqueue((rootId, driveName, PermissionIds(rootPermissions), rootMatch is null ? null : driveName));
        while (folders.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var folder = folders.Dequeue();
            var children = await GetAllAsync(
                $"{Graph}drives/{driveId}/items/{Uri.EscapeDataString(folder.Id)}/children?$select=id,name,webUrl,folder&$top=200", token, ct);

            foreach (var chunk in children.Chunk(BatchSize))
            {
                var permissions = await GetPermissionsAsync(driveId, chunk.Select(c => GetString(c, "id") ?? string.Empty).ToList(), ct);
                for (var i = 0; i < chunk.Length; i++)
                {
                    var child = chunk[i];
                    var path = folder.Path + "/" + (GetString(child, "name") ?? "(no name)");
                    var isFolder = child.TryGetProperty("folder", out var f) && f.ValueKind == JsonValueKind.Object;
                    var (list, error) = permissions[i];
                    if (error is not null)
                    {
                        scan.Failures.Enqueue($"{site.Name} / {path}: {error}");
                    }

                    var type = isFolder ? "Folder" : "File";
                    var url = GetString(child, "webUrl") ?? string.Empty;
                    var own = await MatchAsync(scan, site, list.Where(p => !IsInherited(p, folder.PermissionIds)));
                    var inherited = await MatchAsync(scan, site, list.Where(p => IsInherited(p, folder.PermissionIds)));
                    var source = folder.Source ?? folder.Path;

                    if (own is not null)
                    {
                        var via = new List<string>(own.Via);
                        if (inherited is not null)
                        {
                            via.Add($"Also inherited from '{source}'");
                        }

                        Report(scan, type, site, path, url, Strongest(new[] { own.Access, inherited?.Access ?? own.Access }), via);
                    }
                    else if (inherited is not null && scan.IncludeInherited)
                    {
                        Report(scan, type, site, path, url, inherited.Access, new List<string> { $"Inherited from '{source}'" }.Concat(inherited.Via).ToList());
                    }

                    if (isFolder && GetString(child, "id") is { } childId)
                    {
                        folders.Enqueue((childId, path, PermissionIds(list), own is not null ? path : inherited is not null ? source : null));
                    }
                }

                Interlocked.Add(ref scan.ItemsChecked, chunk.Length);
                scan.ReportProgress();
            }
        }
    }

    private static bool IsInherited(JsonElement permission, HashSet<string> parentIds) =>
        Get(permission, "inheritedFrom") is { } from && from.EnumerateObject().Any()
        || GetString(permission, "id") is { } id && parentIds.Contains(id);

    private static HashSet<string> PermissionIds(IEnumerable<JsonElement> permissions) =>
        permissions.Select(p => GetString(p, "id")).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private sealed record AccessMatch(string Access, List<string> Via);

    /// <summary>The access the permissions give the person, or null if they give none.</summary>
    private async Task<AccessMatch?> MatchAsync(Scan scan, Site site, IEnumerable<JsonElement> permissions)
    {
        var access = new List<string>();
        var via = new List<string>();
        foreach (var permission in permissions)
        {
            var level = AccessLevel(permission);
            if (level is null)
            {
                continue;
            }

            var reasons = await MatchPermissionAsync(scan, site, permission);
            if (reasons.Count > 0)
            {
                access.Add(level);
                via.AddRange(reasons);
            }
        }

        return via.Count > 0 ? new AccessMatch(Strongest(access), via.Distinct().ToList()) : null;
    }

    private static void Report(Scan scan, string type, Site site, string path, string url, string access, List<string> via)
    {
        Interlocked.Increment(ref scan.FoundCount);
        scan.Found.Report(new SharePointAccessItem
        {
            Type = type,
            Site = site.Name,
            Path = path,
            Url = url,
            Access = access,
            Via = string.Join(Environment.NewLine, via)
        });
    }

    private async Task<List<string>> MatchPermissionAsync(Scan scan, Site site, JsonElement permission)
    {
        var reasons = new List<string>();
        var identities = new List<JsonElement>();
        if (Get(permission, "grantedToV2") is { } grantedTo)
        {
            identities.Add(grantedTo);
        }
        if (permission.TryGetProperty("grantedToIdentitiesV2", out var many) && many.ValueKind == JsonValueKind.Array)
        {
            identities.AddRange(many.EnumerateArray());
        }

        foreach (var identity in identities)
        {
            if (Get(identity, "siteGroup") is { } siteGroup)
            {
                reasons.AddRange(await MatchSiteGroupAsync(scan, site, siteGroup));
            }
            if (scan.Matcher.MatchIdentitySet(identity) is { } reason)
            {
                reasons.Add(reason);
            }
        }

        if (Get(permission, "invitation") is { } invitation && scan.Matcher.IsUser(GetString(invitation, "email")))
        {
            reasons.Add(Direct);
        }

        if (Get(permission, "link") is { } link)
        {
            if (reasons.Count > 0)
            {
                return reasons.Select(r => r == Direct ? "Sharing link for specific people" : "Sharing link via " + r).Distinct().ToList();
            }

            // Anyone who has such a link can open the item, so it is listed even though they may not have it.
            switch (GetString(link, "scope"))
            {
                case "anonymous":
                    reasons.Add("Sharing link for anyone");
                    break;
                case "organization" when !scan.Matcher.IsGuest:
                    reasons.Add("Sharing link for the whole organization");
                    break;
            }
        }

        return reasons.Distinct().ToList();
    }

    private async Task<List<string>> MatchSiteGroupAsync(Scan scan, Site site, JsonElement siteGroup)
    {
        var name = GetString(siteGroup, "displayName") ?? GetString(siteGroup, "loginName") ?? "(SharePoint group)";
        var id = GetString(siteGroup, "id");
        var members = await scan.SiteGroups.GetOrAdd(site.WebUrl + "|" + (id ?? name), _ => LoadSiteGroupAsync(scan, site, id, name));

        var reasons = new List<string>();
        foreach (var member in members ?? new List<JsonElement>())
        {
            if (scan.Matcher.MatchLogin(GetString(member, "LoginName")) is { } reason)
            {
                reasons.Add(reason == Direct ? $"SharePoint group '{name}'" : $"SharePoint group '{name}' via {reason}");
            }
        }

        return reasons;
    }

    private async Task<List<JsonElement>?> LoadSiteGroupAsync(Scan scan, Site site, string? id, string name)
    {
        var group = int.TryParse(id, out var number)
            ? $"getbyid({number})"
            : $"getbyname('{Uri.EscapeDataString(name.Replace("'", "''"))}')";
        try
        {
            return await GetAllAsync($"{site.WebUrl}/_api/web/sitegroups/{group}/users?$select=LoginName&$top=5000",
                SharePointToken(site.WebUrl, scan.Token), scan.Token);
        }
        catch (Exception ex) when (IsReadFailure(ex, scan.Token))
        {
            scan.Failures.Enqueue($"{site.Name}: members of SharePoint group '{name}' could not be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>The access level of a permission, or null if it gives no real access (limited access only).</summary>
    private static string? AccessLevel(JsonElement permission)
    {
        var roles = permission.TryGetProperty("roles", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList()
            : new List<string>();

        if (roles.Count > 0 && roles.All(x => x.Contains("limited", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var levels = roles.Select(role => role.ToLowerInvariant() switch
        {
            "owner" or "sp.full control" or "fullcontrol" => "Full control",
            "write" or "sp.edit" or "edit" or "sp.contribute" => "Edit",
            "read" or "sp.read" or "sp.view only" => "Read",
            _ => role
        }).ToList();

        if (levels.Count == 0 && Get(permission, "link") is { } link)
        {
            levels.Add(GetString(link, "type") == "edit" ? "Edit" : "Read");
        }

        return levels.Count == 0 ? "Unknown" : Strongest(levels);
    }

    private static string Strongest(IEnumerable<string> levels)
    {
        var order = new[] { "Site admin", "Full control", "Edit", "Read" };
        var list = levels.Distinct().ToList();
        return order.FirstOrDefault(list.Contains) ?? string.Join(", ", list);
    }

    /// <summary>Reads the permissions of up to 20 items in one Graph batch request, retrying throttled ones.</summary>
    private async Task<(List<JsonElement> Permissions, string? Error)[]> GetPermissionsAsync(string driveId, List<string> itemIds, CancellationToken ct)
    {
        var results = new (List<JsonElement> Permissions, string? Error)[itemIds.Count];
        var pending = Enumerable.Range(0, itemIds.Count).ToList();
        for (var attempt = 0; pending.Count > 0; attempt++)
        {
            var requests = new JsonArray();
            foreach (var i in pending)
            {
                requests.Add((JsonNode)new JsonObject
                {
                    ["id"] = i.ToString(),
                    ["method"] = "GET",
                    ["url"] = $"/drives/{driveId}/items/{Uri.EscapeDataString(itemIds[i])}/permissions"
                });
            }

            using var batch = await SendAsync(HttpMethod.Post, Graph + "$batch", GraphToken(ct),
                new JsonObject { ["requests"] = requests }.ToJsonString(), false, ct);

            var retry = new List<int>();
            var wait = TimeSpan.Zero;
            foreach (var response in batch.RootElement.GetProperty("responses").EnumerateArray())
            {
                var i = int.Parse(GetString(response, "id")!);
                var status = response.GetProperty("status").GetInt32();
                var body = response.TryGetProperty("body", out var b) ? b : default;

                if (status is 429 or 503 or 504 && attempt < MaxRetries)
                {
                    retry.Add(i);
                    var seconds = Get(response, "headers") is { } headers && int.TryParse(GetString(headers, "Retry-After"), out var s) ? s : 0;
                    var delay = seconds > 0 ? TimeSpan.FromSeconds(seconds) : Backoff(attempt);
                    wait = delay > wait ? delay : wait;
                }
                else if (status == 200)
                {
                    var list = body.TryGetProperty("value", out var values) ? values.EnumerateArray().Select(v => v.Clone()).ToList() : new();
                    if (GetString(body, "@odata.nextLink") is { } next)
                    {
                        CheckNextLink(next, new Uri(Graph).Host);
                        list.AddRange(await GetAllAsync(next, GraphToken(ct), ct));
                    }

                    results[i] = (list, null);
                }
                else if (status == 404)
                {
                    results[i] = (new(), null); // Deleted while the scan was running.
                }
                else
                {
                    results[i] = (new(), $"permissions could not be read: {status} {ErrorMessage(body)}".Trim());
                }
            }

            pending = retry;
            if (pending.Count > 0)
            {
                await Task.Delay(wait, ct);
            }
        }

        return results;
    }

    private Func<Task<string>> GraphToken(CancellationToken ct) => () => _appToken(GraphResource, ct);

    private Func<Task<string>> SharePointToken(string webUrl, CancellationToken ct)
    {
        var host = new Uri(webUrl).GetLeftPart(UriPartial.Authority);
        return () => _appToken(host, ct);
    }

    private static bool IsOneDrive(string webUrl) =>
        new Uri(webUrl).Host.EndsWith("-my.sharepoint.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsReadFailure(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested
        && ex is HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException or KeyNotFoundException;

    private async Task<List<JsonElement>> GetAllAsync(string url, Func<Task<string>> token, CancellationToken ct, bool eventual = false)
    {
        var host = new Uri(url).Host;
        var items = new List<JsonElement>();
        string? next = url;
        while (next is not null)
        {
            using var page = await SendAsync(HttpMethod.Get, next, token, null, eventual, ct);
            if (page.RootElement.TryGetProperty("value", out var values) && values.ValueKind == JsonValueKind.Array)
            {
                items.AddRange(values.EnumerateArray().Select(v => v.Clone()));
            }

            next = GetString(page.RootElement, "@odata.nextLink") ?? GetString(page.RootElement, "odata.nextLink");
            if (next is not null)
            {
                CheckNextLink(next, host);
            }
        }

        return items;
    }

    /// <summary>The access token is sent to every page, so never follow a link to another server or without HTTPS.</summary>
    private static void CheckNextLink(string next, string host)
    {
        if (!Uri.TryCreate(next, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The server returned a next page on another host.");
        }
    }

    private async Task<JsonDocument> SendAsync(
        HttpMethod method, string url, Func<Task<string>> token, string? json, bool eventual, CancellationToken ct)
    {
        var sharePoint = !url.StartsWith(GraphResource, StringComparison.OrdinalIgnoreCase);
        for (var attempt = 0; ; attempt++)
        {
            // After Stop, send nothing more. HttpClient leaves this check to its handler.
            ct.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token());
            if (sharePoint)
            {
                request.Headers.Accept.ParseAdd("application/json;odata=nometadata");
            }
            if (eventual)
            {
                request.Headers.Add("ConsistencyLevel", "eventual");
            }
            if (json is not null)
            {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
                && attempt < MaxRetries)
            {
                var retryAfter = response.Headers.RetryAfter;
                var delay = retryAfter?.Delta ?? (retryAfter?.Date - DateTimeOffset.UtcNow) ?? Backoff(attempt);
                await Task.Delay(delay > TimeSpan.Zero ? delay : Backoff(attempt), ct);
                continue;
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                string message;
                try
                {
                    using var error = JsonDocument.Parse(body);
                    message = ErrorMessage(error.RootElement);
                }
                catch (JsonException)
                {
                    message = string.Empty;
                }

                // SharePoint gives the reason for a refused token only in these headers.
                if (message.Length == 0 && sharePoint)
                {
                    message = Header(response, "x-ms-diagnostics") ?? Header(response, "WWW-Authenticate") ?? string.Empty;
                }

                throw new HttpRequestException($"{(int)response.StatusCode} {message}".Trim(), null, response.StatusCode);
            }

            return JsonDocument.Parse(body);
        }
    }

    private static string? Header(HttpResponseMessage response, string name)
    {
        var value = response.Headers.TryGetValues(name, out var values) ? string.Join(" ", values).Trim() : null;
        return string.IsNullOrEmpty(value) ? null : value.Length > 300 ? value[..300] + "…" : value;
    }

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attempt + 1)));

    /// <summary>The message of a Graph or SharePoint error response.</summary>
    private static string ErrorMessage(JsonElement body)
    {
        var message = Get(body, "error") is { } error ? GetString(error, "message")
            : Get(body, "odata.error") is { } spError && Get(spError, "message") is { } m ? GetString(m, "value")
            : null;
        return message is null ? string.Empty : message.Length > 200 ? message[..200] + "…" : message;
    }
}
