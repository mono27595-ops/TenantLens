using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

public sealed class UserCheckResult
{
    /// <summary>The person checked, or null if no user has that UPN, address or object ID.</summary>
    public string? UserName { get; set; }

    /// <summary>The checks of the user, then of each of their devices.</summary>
    public List<HealthCheckItem> Items { get; } = new();
}

/// <summary>
/// Looks for problems around one person: their account, their sign-ins, and the devices Intune lists for them, with
/// what Intune and Defender for Endpoint report about each device. It only reads; device event logs are not
/// read, because collecting them is a device action.
/// </summary>
public sealed partial class UserCheckService
{
    private const string Graph = "https://graph.microsoft.com/v1.0/";
    private const string Beta = "https://graph.microsoft.com/beta/";
    private const string DefenderResource = "https://api.securitycenter.microsoft.com";
    private const string DefenderApi = DefenderResource + "/api/";
    private const int SignInDays = 7;
    private const int AuditDays = 30;
    private const string UserArea = "Account";

    /// <summary>Sign-in "failures" that are only a step of a successful sign-in, such as the MFA prompt.</summary>
    private static readonly HashSet<long> Interrupts = new() { 50058, 50072, 50074, 50076, 50079, 50097, 50125, 50140, 50158, 81010, 81012, 16000, 16003 };

    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(2) };

    private readonly GraphReader _graph;
    private readonly GraphReader _defender;
    private CancellationToken _ct;
    private DateTimeOffset _now;
    private Lazy<Task<List<JsonElement>>>? _signIns;
    private Lazy<Task<List<JsonElement>>>? _audits;
    private Lazy<Task<List<JsonElement>>>? _machines;

    /// <param name="token">App token for a resource: Graph or the Defender API.</param>
    public UserCheckService(Func<string, CancellationToken, Task<string>> token, HttpClient? http = null)
    {
        var client = http ?? SharedHttp;
        _graph = new GraphReader(() => token(AppOnlyAuthService.GraphResource, _ct), client);
        _defender = new GraphReader(() => token(DefenderResource, _ct), client, new Uri(DefenderResource).Host);
    }

    private sealed record Check(string Source, string Name, string Needs, Func<Task<HealthOutcome>> Run);

    /// <summary>Checks that need a product, by the start of their name. Checks not listed need only Entra ID.</summary>
    private static readonly (string Name, string Product)[] Requires =
    {
        ("Directory sync", Products.EntraConnect),
        ("MFA registration", Products.EntraP1),
        ("User risk", Products.EntraP2),
        ("Failed sign-ins", Products.EntraP1),
        ("Blocked by Conditional Access", Products.EntraP1),
        ("Risky sign-ins", Products.EntraP2),
        ("Failed or blocked mail", Products.Exchange),
        ("Open security incidents", Products.DefenderXdr),
        ("eDiscovery holds", Products.Purview),
        ("Suspicious inbox rules", Products.Exchange),
        ("Sign-ins from new countries", Products.EntraP1),
        ("OneDrive storage", Products.SharePoint),
    };

    /// <summary>The products the tenant uses; checks for other products are skipped. Null runs every check.</summary>
    public IReadOnlyCollection<string>? UsedProducts { get; init; }

    private bool Uses(string product) => UsedProducts is null || UsedProducts.Contains(product);

    private bool Available(Check check) =>
        Requires.Where(r => check.Name.StartsWith(r.Name, StringComparison.Ordinal)).All(r => Uses(r.Product));

    /// <param name="done">Reports how many checks have finished, and how many there are.</param>
    public async Task<UserCheckResult> CheckAsync(string userText, DateTimeOffset now, IProgress<(int Done, int Total)>? done, CancellationToken ct)
    {
        _ct = ct;
        _now = now;
        var result = new UserCheckResult();
        if (await FindUserAsync(userText.Trim()) is not { } user)
        {
            return result;
        }

        var id = Text(user, "id")!;
        result.UserName = Text(user, "displayName") ?? Text(user, "userPrincipalName");
        _audits = new Lazy<Task<List<JsonElement>>>(() => _graph.GetAllAsync(
            Graph + $"auditLogs/directoryAudits?$filter=targetResources/any(t:t/id eq '{id}') and activityDateTime ge {Since(AuditDays)}", _ct));
        _signIns = new Lazy<Task<List<JsonElement>>>(() => _graph.GetAllAsync(
            Graph + $"auditLogs/signIns?$filter=userId eq '{id}' and createdDateTime ge {Since(SignInDays)}&$top=999", _ct));

        // Read once and matched by device ID, for every device of the user.
        _machines = new Lazy<Task<List<JsonElement>>>(() => _defender.GetAllAsync(DefenderApi + "machines", _ct));

        var checks = UserChecks(user, id).Concat(SecurityChecks(user, id)).Concat(AccessChecks(id)).ToList();

        // The devices come from Intune, so without it there are no device checks.
        var devices = !Uses(Products.Intune) ? new List<JsonElement>() : await Optional(() => _graph.GetAllAsync(Graph + $"users/{id}/managedDevices?$select=id,deviceName,operatingSystem,complianceState,"
            + "lastSyncDateTime,isEncrypted,azureADDeviceId", _ct));
        if (!Uses(Products.Intune))
        {
            // Nothing to add: the device checks need Intune.
        }
        else if (devices is { Count: > 0 })
        {
            foreach (var device in devices)
            {
                checks.AddRange(DeviceChecks(id, device));
            }
        }
        else
        {
            checks.Add(new Check("Devices", "Intune devices", "DeviceManagementManagedDevices.Read.All", () => Task.FromResult(devices is null
                ? HealthOutcome.NotApplicable("The devices could not be read: the app registration needs DeviceManagementManagedDevices.Read.All.")
                : HealthOutcome.NotApplicable("Intune lists no devices for this user."))));
        }

        checks = checks.Where(Available).ToList();
        var finished = 0;
        foreach (var check in checks)
        {
            var outcome = await RunCheckAsync(check.Run, check.Needs, ct);
            done?.Report((++finished, checks.Count));
            result.Items.Add(new HealthCheckItem
            {
                Area = check.Source,
                Check = check.Name,
                Result = outcome.Status switch { HealthStatus.Pass => "Pass", HealthStatus.Issue => "Issue", _ => "n/a" },
                Details = outcome.Details,
                Needs = check.Needs
            });
        }

        return result;
    }

    private string Since(int days) => _now.AddDays(-days).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private async Task<JsonElement?> FindUserAsync(string text)
    {
        const string Select = "$select=id,displayName,userPrincipalName,mail,accountEnabled,licenseAssignmentStates,onPremisesProvisioningErrors";
        try
        {
            using var found = await _graph.GetAsync(Graph + $"users/{Uri.EscapeDataString(text)}?{Select}", _ct);
            return found.RootElement.Clone();
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            // Not a UPN or object ID. Try it as an email address or alias.
        }

        var address = text.Replace("'", "''").ToLowerInvariant();
        var filter = $"mail eq '{address}' or proxyAddresses/any(p:p eq 'smtp:{address}')";
        var users = await _graph.GetAllAsync(Graph + $"users?$filter={Uri.EscapeDataString(filter)}&$count=true&{Select}", _ct, eventual: true);
        return users.Count switch
        {
            0 => null,
            1 => users[0],
            _ => throw new InvalidOperationException($"{users.Count} users have this address. Check by their UPN instead.")
        };
    }

    private Task<List<JsonElement>> SignInsAsync() => _signIns!.Value;

    /// <summary>Directory changes to the user in the last AuditDays days, read once for the checks that use them.</summary>
    private Task<List<JsonElement>> AuditsAsync() => _audits!.Value;

    /// <summary>Failed sign-ins, without the interrupts that are part of a successful sign-in.</summary>
    private async Task<List<JsonElement>> FailuresAsync() =>
        (await SignInsAsync()).Where(s => Child(s, "status") is { } status && Number(status, "errorCode") is var code && code != 0 && !Interrupts.Contains(code)).ToList();

    private static string Errors(IEnumerable<JsonElement> failures) =>
        Names(failures.GroupBy(f => Number(Child(f, "status")!.Value, "errorCode"))
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key} {Text(Child(g.First(), "status")!.Value, "failureReason")?.TrimEnd('.')} ({g.Count()}×)"));

    private IEnumerable<Check> UserChecks(JsonElement user, string id)
    {
        yield return new Check(UserArea, "Sign-in allowed", "User.Read.All", () => Task.FromResult(Flag(user, "accountEnabled")
            ? HealthOutcome.Pass("The account can sign in.")
            : HealthOutcome.Issue("Sign-in is blocked for this account.")));

        yield return new Check(UserArea, "Licence assignment", "User.Read.All", () =>
        {
            var errors = Array(user, "licenseAssignmentStates").Where(s => Same(Text(s, "state"), "Error"))
                .Select(s => $"{Text(s, "skuId")} ({Text(s, "error")}{(Text(s, "assignedByGroup") is { } g ? ", from a group" : string.Empty)})").ToList();
            return Task.FromResult(errors.Count == 0
                ? HealthOutcome.Pass("All licences are assigned without errors.")
                : HealthOutcome.Issue($"Licences that could not be assigned: {Names(errors)}."));
        });

        yield return new Check(UserArea, "Directory sync", "User.Read.All", () =>
        {
            var errors = Array(user, "onPremisesProvisioningErrors").Select(e => $"{Text(e, "propertyCausingError")}: {Text(e, "category")}").ToList();
            return Task.FromResult(errors.Count == 0
                ? HealthOutcome.Pass("No sync errors.")
                : HealthOutcome.Issue($"Active Directory sync errors: {Names(errors)}."));
        });

        yield return new Check(UserArea, "MFA registration", "AuditLog.Read.All (Entra ID P1)", async () =>
        {
            using var details = await _graph.GetAsync(Graph + $"reports/authenticationMethods/userRegistrationDetails/{id}", _ct);
            var methods = Strings(details.RootElement, "methodsRegistered");
            return !Flag(details.RootElement, "isMfaRegistered")
                ? HealthOutcome.Issue("No MFA method is registered.")
                : methods.All(m => m is "mobilePhone" or "alternateMobilePhone" or "officePhone")
                    ? HealthOutcome.Issue("Only SMS or voice calls are registered, which can be intercepted. Add the Authenticator app or a passkey.")
                    : HealthOutcome.Pass($"Registered: {string.Join(", ", methods)}.");
        });

        yield return new Check(UserArea, "User risk", "IdentityRiskyUser.Read.All (Entra ID P2)", async () =>
        {
            // Graph has a record only for users who were ever at risk; any other failure must not read as "not at risk".
            var risk = await IfExists(async () =>
            {
                using var document = await _graph.GetAsync(Graph + $"identityProtection/riskyUsers/{id}", _ct);
                return (object)document.RootElement.Clone();
            });
            return risk is JsonElement r && Same(Text(r, "riskState"), "atRisk")
                ? HealthOutcome.Issue($"The user is at {Text(r, "riskLevel")} risk since {(Date(r, "riskLastUpdatedDateTime") is { } d ? Day(d) : "an unknown date")}. Review and remediate it in Identity Protection.")
                : HealthOutcome.Pass("The user is not at risk.");
        });

        yield return new Check(UserArea, $"Failed sign-ins (last {SignInDays} days)", "AuditLog.Read.All (Entra ID P1)", async () =>
        {
            var failures = await FailuresAsync();
            return failures.Count == 0
                ? HealthOutcome.Pass($"No failed sign-ins among {Count((await SignInsAsync()).Count, "sign-in")}.")
                : HealthOutcome.Issue($"{Count(failures.Count, "failed sign-in")}: {Errors(failures)}.");
        });

        yield return new Check(UserArea, $"Blocked by Conditional Access (last {SignInDays} days)", "AuditLog.Read.All (Entra ID P1)", async () =>
        {
            var blocked = (await SignInsAsync()).Where(s => Same(Text(s, "conditionalAccessStatus"), "failure")).ToList();
            var policies = blocked.SelectMany(s => Array(s, "appliedConditionalAccessPolicies"))
                .Where(p => Same(Text(p, "result"), "failure")).Select(p => Text(p, "displayName") ?? "?");
            return blocked.Count == 0
                ? HealthOutcome.Pass("No sign-in was blocked by Conditional Access.")
                : HealthOutcome.Issue($"{Count(blocked.Count, "sign-in")} blocked, by: {Names(policies)}.");
        });

        yield return new Check(UserArea, $"Risky sign-ins (last {SignInDays} days)", "AuditLog.Read.All (Entra ID P2 for risk levels)", async () =>
        {
            var risky = (await SignInsAsync()).Where(s => Text(s, "riskLevelDuringSignIn") is "medium" or "high").ToList();
            return risky.Count == 0
                ? HealthOutcome.Pass("No medium or high risk sign-ins.")
                : HealthOutcome.Issue($"{Count(risky.Count, "risky sign-in")}, from: {Names(risky.Select(s => $"{Text(s, "ipAddress")} ({Text(Child(s, "location") ?? default, "countryOrRegion")})"))}.");
        });

        yield return new Check(UserArea, $"Failed directory changes (last {AuditDays} days)", "AuditLog.Read.All", async () =>
        {
            var failed = (await AuditsAsync())
                .Where(a => Same(Text(a, "result"), "failure"))
                .Select(a => $"{Text(a, "activityDisplayName")?.Trim()} ({Text(a, "resultReason")})").ToList();
            return failed.Count == 0
                ? HealthOutcome.Pass("No change to this user failed.")
                : HealthOutcome.Issue($"{Count(failed.Count, "failed change")}: {Names(failed)}.");
        });
    }

    private IEnumerable<Check> DeviceChecks(string userId, JsonElement device)
    {
        var name = Text(device, "deviceName") ?? "(device)";
        var deviceId = Text(device, "id")!;
        var entraId = Text(device, "azureADDeviceId");
        var windows = Same(Text(device, "operatingSystem"), "Windows");

        yield return new Check(name, "Compliance", "DeviceManagementConfiguration.Read.All", async () =>
        {
            var state = Text(device, "complianceState") ?? "unknown";
            if (state is "compliant")
            {
                return HealthOutcome.Pass("Compliant.");
            }

            var failing = (await _graph.GetAllAsync(Beta + $"deviceManagement/managedDevices/{deviceId}/deviceCompliancePolicyStates", _ct))
                .Where(p => Text(p, "state") is "nonCompliant" or "error" or "conflict")
                .SelectMany(p => Array(p, "settingStates").Where(s => Text(s, "state") is "nonCompliant" or "error" or "conflict")
                    .Select(s => $"{Text(p, "displayName")}: {Text(s, "settingName") ?? Text(s, "setting")}")
                    .DefaultIfEmpty($"{Text(p, "displayName")}: {Text(p, "state")}"))
                .ToList();
            return HealthOutcome.Issue($"{state}{(failing.Count > 0 ? ". Failing: " + Names(failing) : string.Empty)}.");
        });

        yield return new Check(name, "Configuration profiles", "DeviceManagementConfiguration.Read.All", async () =>
        {
            var failing = (await _graph.GetAllAsync(Beta + $"deviceManagement/managedDevices/{deviceId}/deviceConfigurationStates", _ct))
                .Where(p => Text(p, "state") is "error" or "conflict" or "nonCompliant")
                .Select(p => $"{Text(p, "displayName")} ({Text(p, "state")})").ToList();
            return failing.Count == 0
                ? HealthOutcome.Pass("No profile has an error or conflict.")
                : HealthOutcome.Issue($"Profiles with errors or conflicts: {Names(failing)}.");
        });

        yield return new Check(name, "App installs", "DeviceManagementApps.Read.All", async () =>
        {
            var failed = (await _graph.GetAllAsync(Beta + $"users/{userId}/mobileAppIntentAndStates", _ct))
                .Where(s => Same(Text(s, "managedDeviceIdentifier"), deviceId))
                .SelectMany(s => Array(s, "mobileAppList"))
                .Where(a => Same(Text(a, "installState"), "failed"))
                .Select(a => Text(a, "displayName") ?? "?").ToList();
            return failed.Count == 0
                ? HealthOutcome.Pass("No app failed to install.")
                : HealthOutcome.Issue($"Failed to install: {Names(failed)}.");
        });

        yield return new Check(name, "Check-in and encryption", "DeviceManagementManagedDevices.Read.All", () =>
        {
            var problems = new List<string>();
            if (Date(device, "lastSyncDateTime") is not { } last || last < _now.AddDays(-7))
            {
                problems.Add($"last check-in {(Date(device, "lastSyncDateTime") is { } d ? Day(d) : "never")}");
            }
            if (Text(device, "operatingSystem") is "Windows" or "macOS" && !Flag(device, "isEncrypted"))
            {
                problems.Add("the disk is not encrypted");
            }
            return Task.FromResult(problems.Count == 0
                ? HealthOutcome.Pass("Checked in during the last 7 days, and encrypted where it applies.")
                : HealthOutcome.Issue(char.ToUpperInvariant(problems[0][0]) + string.Join(", ", problems)[1..] + "."));
        });

        if (windows)
        {
            yield return new Check(name, "Defender antivirus", "DeviceManagementManagedDevices.Read.All", async () =>
            {
                using var state = await _graph.GetAsync(Beta + $"deviceManagement/managedDevices/{deviceId}/windowsProtectionState?$expand=detectedMalwareState", _ct);
                var s = state.RootElement;
                var problems = new List<string>();
                if (s.TryGetProperty("realTimeProtectionEnabled", out var rtp) && rtp.ValueKind == JsonValueKind.False)
                {
                    problems.Add("real-time protection is off");
                }
                if (Flag(s, "signatureUpdateOverdue"))
                {
                    problems.Add("signatures are out of date");
                }
                if (Flag(s, "quickScanOverdue") || Flag(s, "fullScanOverdue"))
                {
                    problems.Add("a scan is overdue");
                }
                if (Flag(s, "rebootRequired"))
                {
                    problems.Add("a restart is needed");
                }
                var malware = Array(s, "detectedMalwareState").Where(m => !Same(Text(m, "state"), "cleaned") && !Same(Text(m, "state"), "removed"))
                    .Select(m => $"{Text(m, "displayName")} ({Text(m, "severity")})").ToList();
                if (malware.Count > 0)
                {
                    problems.Add("malware found: " + Names(malware));
                }
                return problems.Count == 0
                    ? HealthOutcome.Pass("Real-time protection on, signatures current, no malware.")
                    : HealthOutcome.Issue(char.ToUpperInvariant(problems[0][0]) + string.Join("; ", problems)[1..] + ".");
            });

            if (Uses(Products.DefenderEndpoint))
            {
                foreach (var check in DefenderDeviceChecks(name, entraId))
                {
                    yield return check;
                }

                yield return new Check(name, "Defender alerts", "Defender for Endpoint: Machine.Read.All, Alert.Read.All", async () =>
                {
                    if (await MachineAsync(entraId) is not { } machine || Text(machine, "id") is not { } machineId)
                    {
                        return HealthOutcome.NotApplicable("The device is not onboarded to Defender for Endpoint.");
                    }

                    var open = (await _defender.GetAllAsync(DefenderApi + $"machines/{Uri.EscapeDataString(machineId)}/alerts", _ct))
                        .Where(a => Text(a, "status") is "New" or "InProgress")
                        .Select(a => $"{Text(a, "title")} ({Text(a, "severity")})").ToList();
                    return open.Count == 0
                        ? HealthOutcome.Pass("No open Defender alerts.")
                        : HealthOutcome.Issue($"{Count(open.Count, "open alert")}: {Names(open)}.");
                });
            }
        }

        yield return new Check(name, $"Failed sign-ins from this device (last {SignInDays} days)", "AuditLog.Read.All (Entra ID P1)", async () =>
        {
            var failures = (await FailuresAsync()).Where(f => Child(f, "deviceDetail") is { } d && Same(Text(d, "deviceId"), entraId)).ToList();
            return failures.Count == 0
                ? HealthOutcome.Pass("No failed sign-ins from this device.")
                : HealthOutcome.Issue($"{Count(failures.Count, "failed sign-in")}: {Errors(failures)}.");
        });
    }
}
