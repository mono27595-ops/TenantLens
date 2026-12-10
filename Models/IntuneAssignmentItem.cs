namespace TenantLens.Models;

public sealed class IntuneAssignmentItem
{
    public string Category { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>The ID of the Intune object (app, policy, script or profile).</summary>
    public string ObjectId { get; set; } = string.Empty;
    public string Assignment { get; set; } = string.Empty;
    public string GroupName { get; set; } = string.Empty;
    public string GroupId { get; set; } = string.Empty;
}
