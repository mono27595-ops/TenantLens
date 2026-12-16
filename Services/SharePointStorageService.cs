using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

/// <summary>What to look for: folders of at least this size, up to this many levels below a library.</summary>
public sealed record SharePointStorageOptions(long MinimumBytes, int Depth);

public sealed record SharePointStorageProgress(int SitesDone, int SitesTotal);

public sealed class SharePointStorageResult
{
    /// <summary>The largest folders, largest first, at most <see cref="SharePointStorageService.MaxResults"/>.</summary>
    public List<SharePointFolderItem> Items { get; } = new();

    /// <summary>How many folders reached the minimum size, also those left out after the first 100.</summary>
    public int Found { get; set; }
    public int SitesTotal { get; set; }
    public int SitesDone { get; set; }
    public bool Stopped { get; set; }

    /// <summary>Sites, libraries or folders that could not be read, so the result may be incomplete.</summary>
    public List<string> Failures { get; } = new();
}

/// <summary>
/// Finds the largest folders across all SharePoint sites. Graph gives each folder's size with everything inside it,
/// so a folder smaller than the minimum is not opened: nothing inside it can be larger. OneDrives are left out.
/// </summary>
public sealed class SharePointStorageService
{
    public const int MaxResults = 100;
    public const int MaxDepth = 3;

    private const string Graph = "https://graph.microsoft.com/v1.0/";
    private const string ItemSelect = "$select=id,name,size,folder,webUrl&$top=200";
    private const int MaxParallelSites = 4;
    private const string Separator = " › ";

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(2) };

    private readonly GraphReader _graph;

    /// <param name="getToken">Returns a Microsoft Graph access token.</param>
    /// <param name="http">The client for the requests; the shared one when null. Tests pass one with a fake handler.</param>
    public SharePointStorageService(Func<Task<string>> getToken, HttpClient? http = null)
    {
        _graph = new GraphReader(getToken, http ?? SharedHttp);
    }

    private sealed class Scan
    {
        public required SharePointStorageOptions Options { get; init; }
        public required CancellationToken Token { get; init; }
        public ConcurrentBag<SharePointFolderItem> Folders { get; } = new();
        public ConcurrentQueue<string> Failures { get; } = new();
    }

    /// <param name="progress">Reports how many sites have been searched.</param>
    public async Task<SharePointStorageResult> SearchAsync(SharePointStorageOptions options, IProgress<SharePointStorageProgress>? progress, CancellationToken ct)
    {
        var scan = new Scan { Options = options with { Depth = Math.Clamp(options.Depth, 1, MaxDepth), MinimumBytes = Math.Max(0, options.MinimumBytes) }, Token = ct };
        var result = new SharePointStorageResult();

        // OneDrives are personal storage; the User checker shows each one's use.
        var sites = (await _graph.GetAllAsync(Graph + "sites/getAllSites?$select=id,displayName,webUrl", ct))
            .Where(s => Text(s, "id") is not null && !IsOneDrive(Text(s, "webUrl")))
            .ToList();
        result.SitesTotal = sites.Count;
        progress?.Report(new SharePointStorageProgress(0, sites.Count));

        var done = 0;
        using var gate = new SemaphoreSlim(MaxParallelSites);
        try
        {
            await Task.WhenAll(sites.Select(async site =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    await SiteAsync(scan, site);
                    // Counted on its own line: "?." would skip the count too when nobody listens for progress.
                    var finished = Interlocked.Increment(ref done);
                    progress?.Report(new SharePointStorageProgress(finished, sites.Count));
                }
                finally
                {
                    gate.Release();
                }
            }));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stop keeps what was found so far.
            result.Stopped = true;
        }

        var largest = scan.Folders.OrderByDescending(f => f.Bytes).ThenBy(f => f.Location, StringComparer.CurrentCultureIgnoreCase).ToList();
        result.Found = largest.Count;
        result.Items.AddRange(largest.Take(MaxResults));
        result.SitesDone = done;
        result.Failures.AddRange(scan.Failures);
        return result;
    }

    private async Task SiteAsync(Scan scan, JsonElement site)
    {
        var siteName = Text(site, "displayName") ?? Text(site, "webUrl") ?? "?";
        List<JsonElement> drives;
        try
        {
            drives = await _graph.GetAllAsync(Graph + $"sites/{Text(site, "id")}/drives?$select=id,name", scan.Token);
        }
        catch (HttpRequestException ex)
        {
            scan.Failures.Enqueue($"{siteName}: libraries could not be listed: {ex.Message}");
            return;
        }

        foreach (var drive in drives.Where(d => Text(d, "id") is not null))
        {
            var location = siteName + Separator + (Text(drive, "name") ?? "?");
            var driveId = Text(drive, "id")!;
            try
            {
                // The library's own size decides whether any folder in it can reach the minimum.
                using var root = await _graph.GetAsync(Graph + $"drives/{driveId}/root?$select=size", scan.Token);
                if (Number(root.RootElement, "size") >= scan.Options.MinimumBytes)
                {
                    await FolderAsync(scan, driveId, Graph + $"drives/{driveId}/root/children?{ItemSelect}", location, 1);
                }
            }
            catch (HttpRequestException ex)
            {
                scan.Failures.Enqueue($"{location}: {ex.Message}");
            }
        }
    }

    /// <summary>Lists the folders of one level that reach the minimum size, and goes one level deeper into each.</summary>
    private async Task FolderAsync(Scan scan, string driveId, string childrenUrl, string location, int level)
    {
        var folders = (await _graph.GetAllAsync(childrenUrl, scan.Token))
            .Where(i => Child(i, "folder") is not null && Number(i, "size") >= scan.Options.MinimumBytes)
            .ToList();
        foreach (var folder in folders)
        {
            var name = Text(folder, "name") ?? "?";
            var bytes = Number(folder, "size");
            scan.Folders.Add(new SharePointFolderItem
            {
                Location = location,
                Name = name,
                Size = Size(bytes),
                Bytes = bytes,
                Url = Text(folder, "webUrl") ?? string.Empty
            });

            if (level < scan.Options.Depth && Text(folder, "id") is { } id)
            {
                try
                {
                    await FolderAsync(scan, driveId, Graph + $"drives/{driveId}/items/{Uri.EscapeDataString(id)}/children?{ItemSelect}",
                        location + Separator + name, level + 1);
                }
                catch (HttpRequestException ex)
                {
                    scan.Failures.Enqueue($"{location}{Separator}{name}: {ex.Message}");
                }
            }
        }
    }

}
