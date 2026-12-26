namespace TenantLens.Models;

/// <summary>A row of the SharePoint storage results: one folder and the space it takes, with everything inside it.</summary>
public sealed class SharePointFolderItem
{
    /// <summary>Where the folder is: the site, the library and the folders above it.</summary>
    public string Location { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>The size as people read it, such as 1.4 TB.</summary>
    public string Size { get; set; } = string.Empty;

    /// <summary>The size in bytes, so the results sort by size and not by the text.</summary>
    public long Bytes { get; set; }

    public string Url { get; set; } = string.Empty;
}
