using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// Connectors, sync and expiring items.
public sealed partial class HealthCheckService
{
    private const string AreaConnectors = "Connectors and expiring items";

    private IEnumerable<Check> ConnectorChecks()
    {
        yield return new Check(AreaConnectors, "App secrets and certificates", "Application.Read.All", AppCredentialsAsync);
        yield return new Check(AreaConnectors, "SAML signing certificates", "Application.Read.All", SamlCertificatesAsync);
        yield return new Check(AreaConnectors, "Apple push certificate (APNs)", "DeviceManagementServiceConfig.Read.All", ApplePushAsync);
        yield return new Check(AreaConnectors, "Apple enrollment tokens (ADE)", "DeviceManagementServiceConfig.Read.All", AppleEnrollmentAsync);
        yield return new Check(AreaConnectors, "Apple VPP tokens", "DeviceManagementApps.Read.All", AppleVppAsync);
        yield return new Check(AreaConnectors, "Entra Connect / Cloud Sync: last sync", "Organization.Read.All", LastSyncAsync);
        yield return new Check(AreaConnectors, "Entra Connect / Cloud Sync: object errors", "User.Read.All", SyncErrorsAsync);
        yield return new Check(AreaConnectors, "Password hash sync", "OnPremDirectorySynchronization.Read.All", PasswordHashSyncAsync);
        yield return new Check(AreaConnectors, "Intune certificate connectors (NDES/PKCS)", "DeviceManagementConfiguration.Read.All",
            () => ConnectorsAsync(Beta + "deviceManagement/ndesConnectors", "lastConnectionDateTime", "certificate connector"));
        yield return new Check(AreaConnectors, "Intune connector for Active Directory (hybrid Autopilot)", "DeviceManagementConfiguration.Read.All",
            () => ConnectorsAsync(Beta + "deviceManagement/domainJoinConnectors", "lastConnectionDateTime", "Active Directory connector"));
        yield return new Check(AreaConnectors, "Managed Google Play", "DeviceManagementConfiguration.Read.All", GooglePlayAsync);
        yield return new Check(AreaConnectors, "Mobile Threat Defense connectors", "DeviceManagementServiceConfig.Read.All",
            () => PartnersAsync(Graph + "deviceManagement/mobileThreatDefenseConnectors", "Mobile Threat Defense connector"));
        yield return new Check(AreaConnectors, "Device management partners", "DeviceManagementServiceConfig.Read.All",
            () => PartnersAsync(Graph + "deviceManagement/deviceManagementPartners", "partner"));
        yield return new Check(AreaConnectors, "Custom domains verified", "Domain.Read.All", DomainsVerifiedAsync);
    }

    private async Task<HealthOutcome> AppCredentialsAsync()
    {
        var apps = await List(Graph + "applications?$select=displayName,passwordCredentials,keyCredentials&$top=999");
        var expired = new List<string>();
        var expiring = new List<string>();
        foreach (var app in apps)
        {
            var name = Text(app, "displayName") ?? "(no name)";
            foreach (var credential in Array(app, "passwordCredentials").Concat(Array(app, "keyCredentials")))
            {
                if (Date(credential, "endDateTime") is not { } end)
                {
                    continue;
                }
                if (end < _now)
                {
                    expired.Add(name);
                }
                else if (end < _now.AddDays(ExpiryWarningDays))
                {
                    expiring.Add($"{name} ({Day(end)})");
                }
            }
        }

        if (expired.Count == 0 && expiring.Count == 0)
        {
            return HealthOutcome.Pass($"No secret or certificate of the {Count(apps.Count, "app registration")} expires within {ExpiryWarningDays} days.");
        }

        var parts = new List<string>();
        if (expiring.Count > 0)
        {
            parts.Add($"Expiring within {ExpiryWarningDays} days: {Names(expiring)}.");
        }
        if (expired.Count > 0)
        {
            parts.Add($"Already expired, remove if unused: {Names(expired)}.");
        }
        return HealthOutcome.Issue(string.Join(" ", parts));
    }

    private async Task<HealthOutcome> SamlCertificatesAsync()
    {
        var apps = await List(Graph + "servicePrincipals?$filter=preferredSingleSignOnMode eq 'saml'&$select=displayName,preferredTokenSigningKeyEndDateTime");
        if (apps.Count == 0)
        {
            return HealthOutcome.NotApplicable("No app uses SAML single sign-on.");
        }

        var soon = apps
            .Where(a => Date(a, "preferredTokenSigningKeyEndDateTime") is { } end && end < _now.AddDays(ExpiryWarningDays))
            .Select(a => $"{Text(a, "displayName")} ({Day(Date(a, "preferredTokenSigningKeyEndDateTime")!.Value)})")
            .ToList();
        return soon.Count == 0
            ? HealthOutcome.Pass($"The signing certificates of all {Count(apps.Count, "SAML app")} are valid for more than {ExpiryWarningDays} days.")
            : HealthOutcome.Issue($"Expired or expiring within {ExpiryWarningDays} days: {Names(soon)}.");
    }

    private async Task<HealthOutcome> ApplePushAsync()
    {
        var certificate = await Item(Graph + "deviceManagement/applePushNotificationCertificate");
        return Date(certificate, "expirationDateTime") is { } end
            ? Expiry("The Apple push certificate", end)
            : HealthOutcome.NotApplicable("No Apple push certificate is set up, so Apple devices are not managed.");
    }

    private async Task<HealthOutcome> AppleEnrollmentAsync()
    {
        var tokens = await List(Beta + "deviceManagement/depOnboardingSettings");
        return Tokens(tokens, "tokenName", "tokenExpirationDateTime", "Automated Device Enrollment token");
    }

    private async Task<HealthOutcome> AppleVppAsync()
    {
        var tokens = await List(Graph + "deviceAppManagement/vppTokens");
        var broken = tokens.Where(t => Text(t, "state") is { } state && !Same(state, "valid"))
            .Select(t => $"{Text(t, "organizationName") ?? Text(t, "appleId")} ({Text(t, "state")})").ToList();
        var outcome = Tokens(tokens, "organizationName", "expirationDateTime", "VPP token");
        return broken.Count > 0 ? HealthOutcome.Issue($"Not valid: {Names(broken)}. {outcome.Details}".Trim()) : outcome;
    }

    /// <summary>Tokens with an expiry date: n/a when there are none, Issue when one expires soon.</summary>
    private HealthOutcome Tokens(List<JsonElement> tokens, string nameField, string dateField, string kind)
    {
        if (tokens.Count == 0)
        {
            return HealthOutcome.NotApplicable($"No {kind} is set up.");
        }

        var soon = tokens.Where(t => Date(t, dateField) is { } end && end < _now.AddDays(ExpiryWarningDays))
            .Select(t => $"{Text(t, nameField) ?? "(no name)"} ({Day(Date(t, dateField)!.Value)})").ToList();
        return soon.Count == 0
            ? HealthOutcome.Pass($"{Count(tokens.Count, kind)}, all valid for more than {ExpiryWarningDays} days.")
            : HealthOutcome.Issue($"Expired or expiring within {ExpiryWarningDays} days: {Names(soon)}.");
    }

    private HealthOutcome Expiry(string what, DateTimeOffset end) =>
        end < _now ? HealthOutcome.Issue($"{what} expired on {Day(end)}. Renew it with the same Apple ID.")
        : end < _now.AddDays(ExpiryWarningDays) ? HealthOutcome.Issue($"{what} expires on {Day(end)}. Renew it with the same Apple ID.")
        : HealthOutcome.Pass($"{what} is valid until {Day(end)}.");

    private async Task<JsonElement?> SyncedOrganizationAsync()
    {
        var organization = (await List(OrganizationUrl))
            .FirstOrDefault();
        return Flag(organization, "onPremisesSyncEnabled") ? organization : null;
    }

    private async Task<HealthOutcome> LastSyncAsync()
    {
        if (await SyncedOrganizationAsync() is not { } organization)
        {
            return HealthOutcome.NotApplicable("Directory synchronization from Active Directory is not used.");
        }

        return Date(organization, "onPremisesLastSyncDateTime") is { } last && last > _now.AddHours(-3)
            ? HealthOutcome.Pass($"Last sync {Day(last)} {last.ToLocalTime():HH:mm}.")
            : HealthOutcome.Issue(Date(organization, "onPremisesLastSyncDateTime") is { } old
                ? $"Last sync {Day(old)} {old.ToLocalTime():HH:mm}, more than 3 hours ago. Syncs normally run every 30 minutes."
                : "Directory sync is on, but has never completed.");
    }

    private async Task<HealthOutcome> SyncErrorsAsync()
    {
        if (await SyncedOrganizationAsync() is null)
        {
            return HealthOutcome.NotApplicable("Directory synchronization from Active Directory is not used.");
        }

        var users = await List(Graph + "users?$filter=onPremisesSyncEnabled eq true&$select=displayName,onPremisesProvisioningErrors&$count=true&$top=999", eventual: true);
        var failed = users.Where(u => Array(u, "onPremisesProvisioningErrors").Count > 0).Select(u => Text(u, "displayName") ?? "(no name)").ToList();
        return failed.Count == 0
            ? HealthOutcome.Pass($"None of the {Count(users.Count, "synced user")} has a sync error.")
            : HealthOutcome.Issue($"{Count(failed.Count, "synced user")} with sync errors, such as duplicate attributes: {Names(failed)}.");
    }

    private async Task<HealthOutcome> PasswordHashSyncAsync()
    {
        if (await SyncedOrganizationAsync() is null)
        {
            return HealthOutcome.NotApplicable("Directory synchronization from Active Directory is not used.");
        }

        var sync = (await List(Graph + "directory/onPremisesSynchronization")).FirstOrDefault();
        return Child(sync, "features") is { } features && Flag(features, "passwordSyncEnabled")
            ? HealthOutcome.Pass("Password hash sync is on.")
            : HealthOutcome.Issue("Password hash sync is off, so leaked credentials are not detected and cloud sign-in has no fallback if on-premises sign-in fails.");
    }

    private async Task<HealthOutcome> ConnectorsAsync(string url, string lastField, string kind)
    {
        var connectors = await List(url);
        if (connectors.Count == 0)
        {
            return HealthOutcome.NotApplicable($"No {kind} is installed.");
        }

        var unhealthy = connectors
            .Where(c => !Same(Text(c, "state"), "active") || Date(c, lastField) is not { } last || last < _now.AddDays(-2))
            .Select(c => $"{Text(c, "displayName") ?? "(no name)"} ({Text(c, "state") ?? "unknown"}, last seen {(Date(c, lastField) is { } d ? Day(d) : "never")})")
            .ToList();
        return unhealthy.Count == 0
            ? HealthOutcome.Pass($"{Count(connectors.Count, kind)}, all active and seen in the last 2 days.")
            : HealthOutcome.Issue($"Not active or not seen for 2 days: {Names(unhealthy)}.");
    }

    private async Task<HealthOutcome> GooglePlayAsync()
    {
        var settings = await Item(Beta + "deviceManagement/androidManagedStoreAccountEnterpriseSettings");
        if (!Same(Text(settings, "bindStatus"), "bound"))
        {
            return HealthOutcome.NotApplicable("Managed Google Play is not connected.");
        }

        var status = Text(settings, "lastAppSyncStatus");
        return status is null || Same(status, "success") || Same(status, "none")
            ? HealthOutcome.Pass("Managed Google Play is connected, and its last app sync succeeded.")
            : HealthOutcome.Issue($"Managed Google Play is connected, but its last app sync failed ({status}).");
    }

    private async Task<HealthOutcome> PartnersAsync(string url, string kind)
    {
        var partners = (await List(url)).Where(p => !Same(Text(p, "partnerState"), "unavailable")).ToList();
        if (partners.Count == 0)
        {
            return HealthOutcome.NotApplicable($"No {kind} is set up.");
        }

        var unhealthy = partners.Where(p => Text(p, "partnerState") is "unresponsive" or "rejected" or "terminated")
            .Select(p => $"{Text(p, "displayName") ?? Text(p, "id")} ({Text(p, "partnerState")})").ToList();
        return unhealthy.Count == 0
            ? HealthOutcome.Pass($"{Count(partners.Count, kind)}, none unresponsive.")
            : HealthOutcome.Issue($"Unresponsive or no longer connected: {Names(unhealthy)}.");
    }

    private Task<List<JsonElement>> DomainsAsync() => List(Graph + "domains?$select=id,isVerified,supportedServices");

    private async Task<HealthOutcome> DomainsVerifiedAsync()
    {
        var domains = await DomainsAsync();
        var unverified = domains.Where(d => !Flag(d, "isVerified")).Select(d => Text(d, "id") ?? "?").ToList();
        return unverified.Count == 0
            ? HealthOutcome.Pass($"All {Count(domains.Count, "domain")} are verified.")
            : HealthOutcome.Issue($"Not verified: {Names(unverified)}. Verify them or remove them.");
    }
}
