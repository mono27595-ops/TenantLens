using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// Defender and security.
public sealed partial class HealthCheckService
{
    private const string AreaDefender = "Defender and security";

    private IEnumerable<Check> DefenderChecks()
    {
        yield return new Check(AreaDefender, "Open incidents", "SecurityIncident.Read.All", IncidentsAsync);
        yield return new Check(AreaDefender, "Windows devices not onboarded to Defender", "Defender for Endpoint: Machine.Read.All; DeviceManagementManagedDevices.Read.All", NotOnboardedAsync);
        yield return new Check(AreaDefender, "Defender sensors with problems", "Defender for Endpoint: Machine.Read.All", SensorsAsync);
        yield return new Check(AreaDefender, "Exploited critical vulnerabilities", "Defender for Endpoint: Vulnerability.Read.All (Defender Vulnerability Management)", VulnerabilitiesAsync);
        yield return new Check(AreaDefender, "Defender for Identity sensors", "SecurityIdentitiesSensors.Read.All", IdentitySensorsAsync);
        yield return new Check(AreaDefender, "Microsoft Secure Score", "SecurityEvents.Read.All", SecureScoreAsync);
    }

    private async Task<HealthOutcome> IncidentsAsync()
    {
        var open = await List(Graph + "security/incidents?$filter=status eq 'active' or status eq 'inProgress'&$select=displayName,severity,createdDateTime,assignedTo");
        if (open.Count == 0)
        {
            return HealthOutcome.Pass("No open incidents.");
        }

        var bySeverity = string.Join(", ", open.GroupBy(i => Text(i, "severity") ?? "unknown").OrderBy(g => g.Key switch { "high" => 0, "medium" => 1, "low" => 2, _ => 3 })
            .Select(g => $"{g.Count():N0} {g.Key}"));
        var unassigned = open.Count(i => string.IsNullOrEmpty(Text(i, "assignedTo")));
        var oldest = open.Select(i => Date(i, "createdDateTime")).OfType<DateTimeOffset>().DefaultIfEmpty(_now).Min();
        var details = $"{Count(open.Count, "open incident")}: {bySeverity}. {unassigned:N0} unassigned; the oldest is {(int)(_now - oldest).TotalDays:N0} days old.";
        return open.Any(i => Text(i, "severity") is "high" or "medium") || unassigned > 0 ? HealthOutcome.Issue(details) : HealthOutcome.Pass(details);
    }

    private Task<List<System.Text.Json.JsonElement>> MachinesAsync() => DefenderList(DefenderApi + "machines");

    private async Task<HealthOutcome> NotOnboardedAsync()
    {
        var windows = await WindowsDevicesAsync();
        if (windows.Count == 0)
        {
            return HealthOutcome.NotApplicable("No Windows devices are managed by Intune.");
        }

        var onboarded = (await MachinesAsync()).Select(m => Text(m, "aadDeviceId")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = windows.Where(d => !onboarded.Contains(Text(d, "azureADDeviceId") ?? string.Empty)).Select(d => Text(d, "deviceName") ?? "?").ToList();
        return missing.Count == 0
            ? HealthOutcome.Pass($"All {Count(windows.Count, "Windows device")} in Intune are onboarded to Defender for Endpoint.")
            : HealthOutcome.Issue($"{Count(missing.Count, "Windows device")} in Intune not onboarded to Defender for Endpoint: {Names(missing)}.");
    }

    private async Task<HealthOutcome> SensorsAsync()
    {
        var machines = await MachinesAsync();
        if (machines.Count == 0)
        {
            return HealthOutcome.NotApplicable("No devices are onboarded to Defender for Endpoint.");
        }

        // Inactive devices stopped reporting for 7 days, usually because they are off or gone; impaired ones report but not fully.
        var impaired = machines.Where(m => Text(m, "healthStatus") is { } s && s != "Active" && s != "Inactive")
            .Select(m => $"{Text(m, "computerDnsName") ?? "?"} ({Text(m, "healthStatus")})").ToList();
        var inactive = machines.Count(m => Text(m, "healthStatus") == "Inactive");
        var details = $"{inactive:N0} inactive for 7 days or more.";
        return impaired.Count == 0
            ? HealthOutcome.Pass($"No sensor has impaired communication or missing data. {details}")
            : HealthOutcome.Issue($"{Count(impaired.Count, "sensor")} with impaired communication or no data: {Names(impaired)}. {details}");
    }

    private async Task<HealthOutcome> VulnerabilitiesAsync()
    {
        var exploited = (await DefenderList(DefenderApi + "vulnerabilities?$filter=severity eq 'Critical'"))
            .Where(v => Number(v, "exposedMachines") > 0 && (Flag(v, "publicExploit") || Flag(v, "exploitVerified") || Flag(v, "exploitInKit")))
            .OrderByDescending(v => Number(v, "exposedMachines"))
            .Select(v => $"{Text(v, "id") ?? Text(v, "name")} ({Number(v, "exposedMachines"):N0} devices)")
            .ToList();
        return exploited.Count == 0
            ? HealthOutcome.Pass("No device is exposed to a critical vulnerability with a known exploit.")
            : HealthOutcome.Issue($"{Count(exploited.Count, "critical vulnerability", "critical vulnerabilities")} with a known exploit on your devices: {Names(exploited)}.");
    }

    private async Task<HealthOutcome> IdentitySensorsAsync()
    {
        var sensors = await List(Beta + "security/identities/sensors");
        if (sensors.Count == 0)
        {
            return HealthOutcome.NotApplicable("Defender for Identity is not deployed.");
        }

        var unhealthy = sensors.Where(s => !Same(Text(s, "healthStatus"), "healthy"))
            .Select(s => $"{Text(s, "displayName") ?? "?"} ({Text(s, "healthStatus")})").ToList();
        return unhealthy.Count == 0
            ? HealthOutcome.Pass($"All {Count(sensors.Count, "sensor")} are healthy.")
            : HealthOutcome.Issue($"Not healthy: {Names(unhealthy)}.");
    }

    private async Task<HealthOutcome> SecureScoreAsync()
    {
        var scores = (await List(Graph + "security/secureScores?$top=31"))
            .Where(s => Date(s, "createdDateTime") is not null).OrderByDescending(s => Date(s, "createdDateTime")).ToList();
        if (scores.Count == 0)
        {
            return HealthOutcome.NotApplicable("No Secure Score yet.");
        }

        static double Percent(System.Text.Json.JsonElement s) =>
            s.TryGetProperty("maxScore", out var max) && max.GetDouble() > 0 ? 100 * s.GetProperty("currentScore").GetDouble() / max.GetDouble() : 0;
        var now = Percent(scores[0]);
        var change = now - Percent(scores[^1]);
        var trend = scores.Count > 1 ? $", {(change >= 0 ? "up" : "down")} {Math.Abs(change):0.#} points since {Day(Date(scores[^1], "createdDateTime")!.Value)}" : string.Empty;
        var details = $"Secure Score is {now:0.#}%{trend}. Its recommendations are in the Defender portal.";
        return now >= 50 ? HealthOutcome.Pass(details) : HealthOutcome.Issue(details);
    }
}
