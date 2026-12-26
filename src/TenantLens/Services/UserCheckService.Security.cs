using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// Mail flow, security incidents, eDiscovery holds, and Defender for Endpoint data about the user's devices.
public sealed partial class UserCheckService
{
    private const int MailDays = 7;

    private static readonly HashSet<string> BlockedMail = new(StringComparer.OrdinalIgnoreCase) { "failed", "quarantined", "filteredAsSpam" };

    private IEnumerable<Check> SecurityChecks(JsonElement user, string id)
    {
        var upn = Text(user, "userPrincipalName");
        var mail = Text(user, "mail") ?? upn;

        yield return new Check(UserArea, $"Failed or blocked mail (last {MailDays} days)", "ExchangeMessageTrace.Read.All", async () =>
        {
            if (mail is null)
            {
                return HealthOutcome.NotApplicable("The user has no email address.");
            }

            var range = $"receivedDateTime ge {Since(MailDays)} and receivedDateTime le {Since(0)}";
            var address = mail.Replace("'", "''");
            var sent = await MessageTracesAsync($"{range} and senderAddress eq '{address}'");
            var received = await MessageTracesAsync($"{range} and recipientAddress eq '{address}'");
            var blocked = sent.Select(m => (Message: m, Other: "to " + Text(m, "recipientAddress")))
                .Concat(received.Select(m => (Message: m, Other: "from " + Text(m, "senderAddress"))))
                .Where(x => BlockedMail.Contains(Text(x.Message, "status") ?? string.Empty))
                .ToList();
            if (blocked.Count == 0)
            {
                return HealthOutcome.Pass($"None of the {sent.Count:N0} sent and {received.Count:N0} received messages failed or was quarantined or filtered as spam.");
            }

            var counts = string.Join(", ", blocked.GroupBy(x => Text(x.Message, "status")!, StringComparer.OrdinalIgnoreCase)
                .Select(g => $"{g.Count():N0} {Status(g.Key)}"));
            var examples = Names(blocked.Select(x => $"{x.Other} \"{Text(x.Message, "subject")}\" ({Status(Text(x.Message, "status")!)})"));
            return HealthOutcome.Issue($"{counts}: {examples}. See the message trace in the Exchange admin center for the reasons.");
        });

        yield return new Check(UserArea, "Open security incidents involving the user", "SecurityIncident.Read.All, SecurityAlert.Read.All", async () =>
        {
            var incidents = await _graph.GetAllAsync(Graph + "security/incidents?$filter=status eq 'active' or status eq 'inProgress'&$expand=alerts", _ct);
            var mine = incidents.Where(i => Array(i, "alerts").Any(a => Array(a, "evidence").Any(e => Mentions(e, id, upn, mail)))).ToList();
            if (mine.Count == 0)
            {
                return HealthOutcome.Pass("No open Defender XDR incident names this user.");
            }

            var sources = mine.SelectMany(i => Array(i, "alerts")).Select(a => Text(a, "serviceSource")).OfType<string>().Distinct().ToList();
            return HealthOutcome.Issue($"{Count(mine.Count, "open incident")}: {Names(mine.Select(i => $"{Text(i, "displayName")} ({Text(i, "severity")})"))}. "
                + $"From: {string.Join(", ", sources)}.");
        });

        yield return new Check(UserArea, "eDiscovery holds", "eDiscovery.Read.All", async () =>
        {
            var holds = new List<string>();
            var cases = (await _graph.GetAllAsync(Graph + "security/cases/ediscoveryCases", _ct))
                .Where(c => Text(c, "status") is not ("closed" or "closing" or "pendingDelete")).ToList();
            foreach (var @case in cases)
            {
                var caseId = Uri.EscapeDataString(Text(@case, "id") ?? string.Empty);
                foreach (var hold in (await _graph.GetAllAsync(Graph + $"security/cases/ediscoveryCases/{caseId}/legalHolds", _ct)).Where(h => Flag(h, "isEnabled")))
                {
                    var holdId = Uri.EscapeDataString(Text(hold, "id") ?? string.Empty);
                    var sources = await _graph.GetAllAsync(Graph + $"security/cases/ediscoveryCases/{caseId}/legalHolds/{holdId}/userSources", _ct);
                    if (sources.Any(s => Same(Text(s, "email"), mail) || Same(Text(s, "email"), upn)))
                    {
                        holds.Add($"{Text(@case, "displayName")}: {Text(hold, "displayName")}");
                    }
                }
            }

            // A hold is not an error, but it explains why content cannot be deleted, so it is shown as an issue to look at.
            return holds.Count == 0
                ? HealthOutcome.Pass($"Not in any eDiscovery hold ({Count(cases.Count, "open case")} checked).")
                : HealthOutcome.Issue($"The mailbox is held, so its content cannot be permanently deleted: {Names(holds)}.");
        });
    }

    private Task<List<JsonElement>> MessageTracesAsync(string filter) =>
        _graph.GetAllAsync(Graph + "admin/exchange/tracing/messageTraces?$filter=" + Uri.EscapeDataString(filter), _ct);

    private static string Status(string status) => status.ToLowerInvariant() switch
    {
        "filteredasspam" => "filtered as spam",
        var s => s
    };

    /// <summary>Whether a piece of alert evidence is about the user: their account, their mailbox or mail sent to them.</summary>
    private static bool Mentions(JsonElement evidence, string id, string? upn, string? mail) =>
        Child(evidence, "userAccount") is { } account && (Same(Text(account, "azureAdUserId"), id) || Same(Text(account, "userPrincipalName"), upn))
        || mail is not null && (Same(Text(evidence, "primaryAddress"), mail) || Same(Text(evidence, "recipientEmailAddress"), mail));

    private IEnumerable<Check> DefenderDeviceChecks(string name, string? entraId)
    {
        yield return new Check(name, "Defender for Endpoint", "Defender for Endpoint: Machine.Read.All", async () =>
        {
            if (await MachineAsync(entraId) is not { } machine)
            {
                return HealthOutcome.Issue("The device is not onboarded to Defender for Endpoint, so it is not protected or monitored by it.");
            }

            var problems = new List<string>();
            if (await LatestActionAsync(Text(machine, "id")!, "Isolate", "Unisolate") is { } isolated)
            {
                problems.Add($"isolated from the network since {isolated}");
            }
            if (await LatestActionAsync(Text(machine, "id")!, "RestrictCodeExecution", "UnrestrictCodeExecution") is { } restricted)
            {
                problems.Add($"app execution restricted since {restricted}");
            }
            if (Text(machine, "healthStatus") is { } health && health != "Active")
            {
                problems.Add($"sensor {health}");
            }
            if (Text(machine, "riskScore") is "High" or "Medium")
            {
                problems.Add($"{Text(machine, "riskScore")!.ToLowerInvariant()} risk score");
            }
            if (Same(Text(machine, "exposureLevel"), "High"))
            {
                problems.Add("high exposure level");
            }
            if (Date(machine, "lastSeen") is { } seen && seen < _now.AddDays(-7))
            {
                problems.Add($"last seen {Day(seen)}");
            }

            return problems.Count == 0
                ? HealthOutcome.Pass($"Onboarded and active, not isolated or restricted, risk {Text(machine, "riskScore") ?? "unknown"}, exposure {Text(machine, "exposureLevel") ?? "unknown"}.")
                : HealthOutcome.Issue(char.ToUpperInvariant(problems[0][0]) + string.Join("; ", problems)[1..] + ".");
        });

        yield return new Check(name, "Critical vulnerabilities", "Defender for Endpoint: Machine.Read.All, Vulnerability.Read.All", async () =>
        {
            if (await MachineAsync(entraId) is not { } machine)
            {
                return HealthOutcome.NotApplicable("The device is not onboarded to Defender for Endpoint.");
            }

            var exploited = (await _defender.GetAllAsync(DefenderApi + $"machines/{Uri.EscapeDataString(Text(machine, "id")!)}/vulnerabilities", _ct))
                .Where(v => Same(Text(v, "severity"), "Critical") && (Flag(v, "publicExploit") || Flag(v, "exploitVerified") || Flag(v, "exploitInKit")))
                .Select(v => Text(v, "id") ?? Text(v, "name") ?? "?").ToList();
            return exploited.Count == 0
                ? HealthOutcome.Pass("No critical vulnerability with a known exploit.")
                : HealthOutcome.Issue($"{Count(exploited.Count, "critical vulnerability", "critical vulnerabilities")} with a known exploit: {Names(exploited)}. Update the affected software.");
        });
    }

    private async Task<JsonElement?> MachineAsync(string? entraId)
    {
        var machine = (await _machines!.Value).FirstOrDefault(m => entraId is not null && Same(Text(m, "aadDeviceId"), entraId));
        return Text(machine, "id") is null ? null : machine;
    }

    /// <summary>
    /// The date of the latest action that turned a state on, when no later action turned it off again; null when the
    /// state is off. Pending actions count, since the device is about to be in that state.
    /// </summary>
    private async Task<string?> LatestActionAsync(string machineId, string on, string off)
    {
        var latest = (await _defender.GetAllAsync(DefenderApi + $"machineactions?$filter=machineId eq '{Uri.EscapeDataString(machineId)}'", _ct))
            .Where(a => (Same(Text(a, "type"), on) || Same(Text(a, "type"), off)) && Text(a, "status") is "Succeeded" or "Pending" or "InProgress")
            .OrderByDescending(a => Date(a, "creationDateTimeUtc"))
            .FirstOrDefault();
        return Same(Text(latest, "type"), on) && Date(latest, "creationDateTimeUtc") is { } when ? Day(when) : null;
    }
}
