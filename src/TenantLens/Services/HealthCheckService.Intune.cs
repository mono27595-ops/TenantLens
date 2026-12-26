using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// Intune and devices.
public sealed partial class HealthCheckService
{
    private const string AreaIntune = "Intune and devices";

    private const string ManagedDevicesUrl = Graph + "deviceManagement/managedDevices?$select=id,deviceName,operatingSystem,osVersion,complianceState,"
        + "lastSyncDateTime,isEncrypted,azureADDeviceId,serialNumber";

    private IEnumerable<Check> IntuneChecks()
    {
        yield return new Check(AreaIntune, "Noncompliant devices", "DeviceManagementManagedDevices.Read.All", NoncompliantAsync);
        yield return new Check(AreaIntune, "Devices without a compliance policy", "DeviceManagementConfiguration.Read.All", SecureByDefaultAsync);
        yield return new Check(AreaIntune, "Devices not checked in for 30 days", "DeviceManagementManagedDevices.Read.All", NotCheckedInAsync);
        yield return new Check(AreaIntune, "BitLocker encryption", "DeviceManagementManagedDevices.Read.All", BitLockerAsync);
        yield return new Check(AreaIntune, "BitLocker recovery keys stored in Entra ID", "DeviceManagementManagedDevices.Read.All, BitlockerKey.ReadBasic.All", RecoveryKeysAsync);
        yield return new Check(AreaIntune, "Windows LAPS coverage", "DeviceManagementManagedDevices.Read.All, DeviceLocalCredential.ReadBasic.All", LapsAsync);
        yield return new Check(AreaIntune, "Windows 10 devices", "DeviceManagementManagedDevices.Read.All", Windows10Async);
        yield return new Check(AreaIntune, "Duplicate devices", "DeviceManagementManagedDevices.Read.All", DuplicatesAsync);
        yield return new Check(AreaIntune, "Autopilot failures in the last 30 days", "DeviceManagementManagedDevices.Read.All", AutopilotFailuresAsync);
        yield return new Check(AreaIntune, "Unassigned policies and profiles", "DeviceManagementConfiguration.Read.All", UnassignedPoliciesAsync);
    }

    private Task<List<JsonElement>> ManagedDevicesAsync() => List(ManagedDevicesUrl);

    private static bool IsWindows(JsonElement device) => Same(Text(device, "operatingSystem"), "Windows");

    private async Task<List<JsonElement>> WindowsDevicesAsync() => (await ManagedDevicesAsync()).Where(IsWindows).ToList();

    private async Task<HealthOutcome> NoncompliantAsync()
    {
        var devices = await ManagedDevicesAsync();
        if (devices.Count == 0)
        {
            return HealthOutcome.NotApplicable("No devices are managed by Intune.");
        }

        int Of(params string[] states) => devices.Count(d => states.Contains(Text(d, "complianceState") ?? "unknown", StringComparer.OrdinalIgnoreCase));
        var noncompliant = Of("noncompliant", "conflict", "error");
        var details = $"{noncompliant:N0} noncompliant, {Of("inGracePeriod"):N0} in grace period, {Of("unknown"):N0} not evaluated, of {devices.Count:N0} devices.";
        return noncompliant == 0 ? HealthOutcome.Pass(details) : HealthOutcome.Issue(details);
    }

    private async Task<HealthOutcome> SecureByDefaultAsync()
    {
        var management = await Item(Graph + "deviceManagement?$select=settings");
        return Child(management, "settings") is { } settings && Flag(settings, "secureByDefault")
            ? HealthOutcome.Pass("Devices without a compliance policy are marked not compliant.")
            : HealthOutcome.Issue("Devices without a compliance policy are marked compliant, so Conditional Access trusts devices nobody checked.");
    }

    private async Task<HealthOutcome> NotCheckedInAsync()
    {
        var devices = await ManagedDevicesAsync();
        if (devices.Count == 0)
        {
            return HealthOutcome.NotApplicable("No devices are managed by Intune.");
        }

        var old = devices.Where(d => Date(d, "lastSyncDateTime") is not { } last || last < _now.AddDays(-30)).Select(d => Text(d, "deviceName") ?? "?").ToList();
        return old.Count == 0
            ? HealthOutcome.Pass($"All {Count(devices.Count, "device")} checked in during the last 30 days.")
            : HealthOutcome.Issue($"{Count(old.Count, "device")} did not check in for 30 days: {Names(old)}.");
    }

    private async Task<HealthOutcome> BitLockerAsync()
    {
        var windows = await WindowsDevicesAsync();
        if (windows.Count == 0)
        {
            return HealthOutcome.NotApplicable("No Windows devices are managed by Intune.");
        }

        var unencrypted = windows.Where(d => !Flag(d, "isEncrypted")).Select(d => Text(d, "deviceName") ?? "?").ToList();
        return unencrypted.Count == 0
            ? HealthOutcome.Pass($"All {Count(windows.Count, "Windows device")} are encrypted.")
            : HealthOutcome.Issue($"{Count(unencrypted.Count, "Windows device")} not encrypted: {Names(unencrypted)}.");
    }

    private async Task<HealthOutcome> RecoveryKeysAsync()
    {
        var encrypted = (await WindowsDevicesAsync()).Where(d => Flag(d, "isEncrypted")).ToList();
        if (encrypted.Count == 0)
        {
            return HealthOutcome.NotApplicable("No encrypted Windows devices are managed by Intune.");
        }

        // Only the key IDs and device IDs are read, never the keys themselves.
        var withKey = (await List(Graph + "informationProtection/bitlocker/recoveryKeys?$select=id,deviceId"))
            .Select(k => Text(k, "deviceId")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = encrypted.Where(d => !withKey.Contains(Text(d, "azureADDeviceId") ?? string.Empty)).Select(d => Text(d, "deviceName") ?? "?").ToList();
        return missing.Count == 0
            ? HealthOutcome.Pass($"Every encrypted Windows device has its recovery key stored in Entra ID.")
            : HealthOutcome.Issue($"{Count(missing.Count, "encrypted device")} without a recovery key in Entra ID, so it cannot be unlocked if needed: {Names(missing)}.");
    }

    private async Task<HealthOutcome> LapsAsync()
    {
        var windows = await WindowsDevicesAsync();
        // Only the device names and IDs are read, never the passwords.
        var covered = (await List(Graph + "directory/deviceLocalCredentials?$select=id,deviceName"))
            .Select(c => Text(c, "id")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (covered.Count == 0)
        {
            return HealthOutcome.NotApplicable("Windows LAPS is not in use: no device has backed up its local admin password to Entra ID.");
        }

        var missing = windows.Where(d => !covered.Contains(Text(d, "azureADDeviceId") ?? string.Empty)).Select(d => Text(d, "deviceName") ?? "?").ToList();
        return missing.Count == 0
            ? HealthOutcome.Pass($"All {Count(windows.Count, "Windows device")} back up their local admin password.")
            : HealthOutcome.Issue($"{Count(missing.Count, "Windows device")} without a LAPS password in Entra ID: {Names(missing)}.");
    }

    private async Task<HealthOutcome> Windows10Async()
    {
        var windows = await WindowsDevicesAsync();
        if (windows.Count == 0)
        {
            return HealthOutcome.NotApplicable("No Windows devices are managed by Intune.");
        }

        // Windows 11 starts at build 22000; Windows 10 builds are 10.0.1xxxx.
        var old = windows.Where(d => (Text(d, "osVersion") ?? string.Empty).StartsWith("10.0.1", StringComparison.Ordinal))
            .Select(d => Text(d, "deviceName") ?? "?").ToList();
        return old.Count == 0
            ? HealthOutcome.Pass("No Windows 10 devices.")
            : HealthOutcome.Issue($"{Count(old.Count, "device")} still on Windows 10, whose support ended in October 2025 unless covered by Extended Security Updates: {Names(old)}.");
    }

    private async Task<HealthOutcome> DuplicatesAsync()
    {
        var duplicates = (await ManagedDevicesAsync())
            .Where(d => Text(d, "serialNumber") is { Length: > 3 } serial && !Same(serial, "Default string") && !Same(serial, "To be filled by O.E.M."))
            .GroupBy(d => Text(d, "serialNumber")!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} ({g.Count()}×)")
            .ToList();
        return duplicates.Count == 0
            ? HealthOutcome.Pass("No serial number appears on more than one device.")
            : HealthOutcome.Issue($"{Count(duplicates.Count, "serial number")} on more than one device, usually old records left after a reset: {Names(duplicates)}.");
    }

    private async Task<HealthOutcome> AutopilotFailuresAsync()
    {
        var failures = (await List(Beta + "deviceManagement/autopilotEvents"))
            .Where(e => Same(Text(e, "deploymentState"), "failure") && Date(e, "eventDateTime") is { } when && when > _now.AddDays(-30))
            .Select(e => Text(e, "deviceSerialNumber") ?? Text(e, "managedDeviceName") ?? "?")
            .ToList();
        return failures.Count == 0
            ? HealthOutcome.Pass("No Autopilot deployment failed in the last 30 days.")
            : HealthOutcome.Issue($"{Count(failures.Count, "failed deployment")} in the last 30 days: {Names(failures)}.");
    }

    private async Task<HealthOutcome> UnassignedPoliciesAsync()
    {
        var all = new List<JsonElement>();
        all.AddRange(await List(Graph + "deviceManagement/deviceCompliancePolicies?$select=displayName&$expand=assignments"));
        all.AddRange(await List(Graph + "deviceManagement/deviceConfigurations?$select=displayName&$expand=assignments"));
        all.AddRange(await List(Beta + "deviceManagement/configurationPolicies?$select=name&$expand=assignments"));
        if (all.Count == 0)
        {
            return HealthOutcome.NotApplicable("No compliance policies or configuration profiles.");
        }

        var unassigned = all.Where(p => Array(p, "assignments").Count == 0).Select(p => Text(p, "displayName") ?? Text(p, "name") ?? "?").ToList();
        return unassigned.Count == 0
            ? HealthOutcome.Pass($"All {Count(all.Count, "policy", "policies")} and profiles are assigned.")
            : HealthOutcome.Issue($"{Count(unassigned.Count, "policy", "policies")} or profiles assigned to nobody: {Names(unassigned)}. Assign or delete them.");
    }
}
