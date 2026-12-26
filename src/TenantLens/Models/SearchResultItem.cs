namespace TenantLens.Models;

public sealed class SearchResultItem
{
    public string ObjectType { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Account { get; set; } = string.Empty;
    public string MatchedProperty { get; set; } = string.Empty;
    public string ObjectId { get; set; } = string.Empty;
}
