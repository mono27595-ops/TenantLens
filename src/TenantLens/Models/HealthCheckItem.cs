namespace TenantLens.Models;

/// <summary>One check of the tenant check and its result.</summary>
public sealed class HealthCheckItem
{
    public string Area { get; set; } = string.Empty;
    public string Check { get; set; } = string.Empty;

    /// <summary>Pass, Issue or n/a.</summary>
    public string Result { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;

    /// <summary>The permission or role the check needs, shown when it could not run.</summary>
    public string Needs { get; set; } = string.Empty;

    /// <summary>True for a recommendation listed under its check, so the totals can count checks and recommendations apart.</summary>
    public bool IsRecommendation { get; set; }
}
