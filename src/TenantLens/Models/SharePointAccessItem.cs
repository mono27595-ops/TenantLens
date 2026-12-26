namespace TenantLens.Models;

public sealed class SharePointAccessItem
{
    /// <summary>Site, Library, Folder or File.</summary>
    public string Type { get; set; } = string.Empty;
    public string Site { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Access { get; set; } = string.Empty;
    public string Via { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
}
