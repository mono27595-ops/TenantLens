using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// SharePoint, licensing and service.
public sealed partial class HealthCheckService
{
    private const string AreaSharePoint = "SharePoint and OneDrive";
    private const string AreaLicensing = "Licensing and service";

    private IEnumerable<Check> SharePointAndLicensingChecks()
    {
        yield return new Check(AreaSharePoint, "Tenant sharing level", "SharePointTenantSettings.Read.All", SharingLevelAsync);
        yield return new Check(AreaLicensing, "Unassigned licences", "LicenseAssignment.Read.All", UnassignedLicencesAsync);
        yield return new Check(AreaLicensing, "Subscriptions expiring or suspended", "LicenseAssignment.Read.All", SubscriptionsAsync);
        yield return new Check(AreaLicensing, "Service health incidents", "ServiceHealth.Read.All", ServiceIssuesAsync);
        yield return new Check(AreaLicensing, "Message center actions due", "ServiceMessage.Read.All", MessageCenterAsync);
        yield return new Check(AreaLicensing, "Security and technical contacts", "Organization.Read.All", ContactsAsync);
    }

    private async Task<HealthOutcome> SharingLevelAsync()
    {
        var level = Text(await Item(Graph + "admin/sharepoint/settings"), "sharingCapability");
        return level switch
        {
            "externalUserAndGuestSharing" => HealthOutcome.Issue("SharePoint and OneDrive allow \"Anyone\" links, which work without signing in. Limit sharing to new and existing guests unless anonymous links are needed."),
            "disabled" => HealthOutcome.Pass("Sharing is limited to people in the organization."),
            "existingExternalUserSharingOnly" => HealthOutcome.Pass("Sharing is limited to existing guests."),
            _ => HealthOutcome.Pass("Sharing is limited to new and existing guests, who must sign in.")
        };
    }

    private async Task<HealthOutcome> UnassignedLicencesAsync()
    {
        // Free and self-service products come with thousands of units; they are not worth reporting.
        var unused = (await List(Graph + "subscribedSkus?$select=skuPartNumber,capabilityStatus,consumedUnits,prepaidUnits"))
            .Where(s => Same(Text(s, "capabilityStatus"), "Enabled") && Child(s, "prepaidUnits") is { } units && Number(units, "enabled") is > 0 and < 10000)
            .Select(s => (Name: Text(s, "skuPartNumber") ?? "?", Free: Number(Child(s, "prepaidUnits")!.Value, "enabled") - Number(s, "consumedUnits")))
            .Where(s => s.Free > 0)
            .OrderByDescending(s => s.Free)
            .Select(s => $"{s.Name} ({s.Free:N0})")
            .ToList();
        return unused.Count == 0
            ? HealthOutcome.Pass("Every paid licence is assigned.")
            : HealthOutcome.Issue($"Unassigned licences: {Names(unused)}. Reduce them at renewal, unless kept for new staff.");
    }

    private async Task<HealthOutcome> SubscriptionsAsync()
    {
        var problems = (await List(Graph + "directory/subscriptions"))
            .Where(s => Text(s, "status") is "Warning" or "Suspended" or "LockedOut"
                || Flag(s, "isTrial") && Date(s, "nextLifecycleDateTime") is { } next && next < _now.AddDays(30))
            .Select(s => $"{Text(s, "skuPartNumber") ?? "?"} ({(Flag(s, "isTrial") ? "trial" : Text(s, "status"))}{(Date(s, "nextLifecycleDateTime") is { } d ? ", " + Day(d) : string.Empty)})")
            .ToList();
        return problems.Count == 0
            ? HealthOutcome.Pass("No subscription is expired, suspended or a trial ending within 30 days.")
            : HealthOutcome.Issue($"Expired, suspended or ending soon: {Names(problems)}.");
    }

    private async Task<HealthOutcome> ServiceIssuesAsync()
    {
        var open = (await List(Graph + "admin/serviceAnnouncement/issues?$filter=isResolved eq false"))
            .Where(i => Same(Text(i, "classification"), "incident")).ToList();
        return open.Count == 0
            ? HealthOutcome.Pass("No open service incidents.")
            : HealthOutcome.Issue($"{Count(open.Count, "open incident")} in Microsoft 365 services: {Names(open.Select(i => $"{Text(i, "service")}: {Text(i, "title")}"))}.");
    }

    private async Task<HealthOutcome> MessageCenterAsync()
    {
        var due = (await List(Graph + "admin/serviceAnnouncement/messages?$select=title,actionRequiredByDateTime"))
            .Where(m => Date(m, "actionRequiredByDateTime") is { } by && by >= _now && by < _now.AddDays(ExpiryWarningDays))
            .OrderBy(m => Date(m, "actionRequiredByDateTime"))
            .Select(m => $"{Text(m, "title")} (by {Day(Date(m, "actionRequiredByDateTime")!.Value)})")
            .ToList();
        return due.Count == 0
            ? HealthOutcome.Pass($"No Message center post asks for action within {ExpiryWarningDays} days.")
            : HealthOutcome.Issue($"Action required within {ExpiryWarningDays} days: {Names(due)}.");
    }

    private async Task<HealthOutcome> ContactsAsync()
    {
        var organization = (await List(OrganizationUrl)).First();
        var missing = new List<string>();
        if (Strings(organization, "technicalNotificationMails").Count == 0)
        {
            missing.Add("technical contact");
        }
        if (Strings(organization, "securityComplianceNotificationMails").Count == 0)
        {
            missing.Add("security contact");
        }

        return missing.Count == 0
            ? HealthOutcome.Pass("Technical and security contacts are set, so Microsoft can reach you about incidents.")
            : HealthOutcome.Issue($"No {string.Join(" or ", missing)} in the organization profile, so Microsoft's notices may not reach anyone.");
    }
}
