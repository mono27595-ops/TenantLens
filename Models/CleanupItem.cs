namespace TenantLens.Models;

/// <summary>A user, device or group that may no longer be needed.</summary>
public sealed class CleanupItem
{
    /// <summary>User, Guest, Entra device, Intune device or Group.</summary>
    public string Type { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>UPN, operating system or group type, and whether the object is synced from on-premises.</summary>
    public string Details { get; set; } = string.Empty;

    /// <summary>The date of the last sign-in or check-in, "Never", or "n/a" for groups.</summary>
    public string LastActivity { get; set; } = string.Empty;
    public string Created { get; set; } = string.Empty;

    /// <summary>Why the object is listed, such as "No sign-in for 90 days" or "No members".</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>
    /// Enabled or Disabled for users and Entra devices, and whether an Intune device has a primary user; "n/a" for groups
    /// and where Graph does not say.
    /// </summary>
    public string Status { get; set; } = string.Empty;
    public string ObjectId { get; set; } = string.Empty;
}
