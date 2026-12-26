namespace TenantLens.Models;

/// <summary>A request or submission a user made: an app consent request, a reported email or an access package request.</summary>
public sealed class RequestItem
{
    /// <summary>App consent, Reported email or Access package.</summary>
    public string Type { get; set; } = string.Empty;
    public string RequestedBy { get; set; } = string.Empty;

    /// <summary>What was asked for: the app and its permissions, the reported message, or the access package.</summary>
    public string Subject { get; set; } = string.Empty;
    public string Requested { get; set; } = string.Empty;

    /// <summary>Pending, Approved, Denied, Not reviewed and so on, in the words of the admin center.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>The user's reason, or what Microsoft found in a reported email.</summary>
    public string Details { get; set; } = string.Empty;

    /// <summary>True while an admin still has to act on it, for the "Only pending" filter.</summary>
    public bool IsPending { get; set; }
}
