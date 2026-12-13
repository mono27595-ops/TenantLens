using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// The open recommendations of Microsoft's own panels: Secure Score improvement actions, Entra ID recommendations and
// Defender for Endpoint security recommendations. Each one becomes its own row under the check that read it.
public sealed partial class HealthCheckService
{
    private const string AreaRecommendations = "Recommendations";

    /// <summary>Defender can list hundreds of software updates; the rows show the ones with the most impact.</summary>
    private const int MaxDefenderRecommendations = 25;

    private IEnumerable<Check> RecommendationChecks()
    {
        yield return new Check(AreaRecommendations, "Secure Score improvement actions", "SecurityEvents.Read.All", SecureScoreActionsAsync);
        yield return new Check(AreaRecommendations, "Entra ID recommendations", "DirectoryRecommendations.Read.All", EntraRecommendationsAsync);
        yield return new Check(AreaRecommendations, "Defender for Endpoint security recommendations",
            "Defender for Endpoint: SecurityRecommendation.Read.All", DefenderRecommendationsAsync);
    }

    private async Task<HealthOutcome> SecureScoreActionsAsync()
    {
        // The same read as the Secure Score check, so it is shared. The newest day holds the points of each action.
        var latest = (await List(Graph + "security/secureScores?$top=31"))
            .Where(s => Date(s, "createdDateTime") is not null).OrderByDescending(s => Date(s, "createdDateTime")).FirstOrDefault();
        if (latest.ValueKind != JsonValueKind.Object)
        {
            return HealthOutcome.NotApplicable("No Secure Score yet.");
        }

        var points = Array(latest, "controlScores")
            .Where(c => Text(c, "controlName") is not null)
            .GroupBy(c => Text(c, "controlName")!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Real(g.First(), "score"), StringComparer.OrdinalIgnoreCase);

        // Actions the tenant does not score are left out: they do not apply to its licences.
        var applicable = (await List(Graph + "security/secureScoreControlProfiles"))
            .Where(p => !Flag(p, "deprecated") && Real(p, "maxScore") > 0 && Text(p, "id") is { } id && points.ContainsKey(id))
            .ToList();
        if (applicable.Count == 0)
        {
            return HealthOutcome.NotApplicable("Secure Score lists no improvement actions for this tenant yet.");
        }

        var notDone = applicable.Where(p => points[Text(p, "id")!] < Real(p, "maxScore")).ToList();

        // An action marked in the Defender portal as risk accepted or handled by a third party is a decision, not a gap.
        var handled = notDone.Count(p => LatestState(p) is "ignored" or "thirdparty");
        var open = notDone.Where(p => LatestState(p) is not ("ignored" or "thirdparty"))
            .OrderByDescending(p => Real(p, "maxScore") - points[Text(p, "id")!])
            .ThenBy(p => Number(p, "rank"))
            .ToList();

        var marked = handled > 0 ? $" {Count(handled, "action")} marked as risk accepted or third party left out." : string.Empty;
        if (open.Count == 0)
        {
            return HealthOutcome.Pass($"All {Count(applicable.Count, "improvement action")} are done.{marked}");
        }

        var findings = open.Select(p =>
        {
            var score = points[Text(p, "id")!];
            var details = $"{Text(p, "service") ?? "Microsoft 365"}: {score:0.#} of {Real(p, "maxScore"):0.#} points. "
                + $"User impact {Lower(Text(p, "userImpact"))}, effort {Lower(Text(p, "implementationCost"))}.";
            return new HealthFinding("Secure Score: " + (Text(p, "title") ?? Text(p, "id")), WithLink(details, Text(p, "actionUrl")));
        }).ToList();

        var missing = open.Sum(p => Real(p, "maxScore") - points[Text(p, "id")!]);
        return HealthOutcome.Issue($"{open.Count:N0} of {Count(applicable.Count, "improvement action")} open, worth {missing:0.#} points. "
            + $"Each is listed below, most points first.{marked}") with { Findings = findings };
    }

    private static string? LatestState(JsonElement profile) =>
        Array(profile, "controlStateUpdates").OrderByDescending(u => Date(u, "updatedDateTime")).Select(u => Text(u, "state")?.ToLowerInvariant())
            .FirstOrDefault();

    private async Task<HealthOutcome> EntraRecommendationsAsync()
    {
        // Postponed, dismissed and completed ones are decisions or done, so only active ones are listed.
        var active = (await List(Beta + "directory/recommendations"))
            .Where(r => Same(Text(r, "status"), "active"))
            .OrderBy(r => Text(r, "priority")?.ToLowerInvariant() switch { "high" => 0, "medium" => 1, "low" => 2, _ => 3 })
            .ThenBy(r => Text(r, "displayName"), StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (active.Count == 0)
        {
            return HealthOutcome.Pass("No active Entra ID recommendations.");
        }

        var findings = active.Select(r =>
        {
            var link = Array(r, "actionSteps").OrderBy(s => Number(s, "stepNumber"))
                .Select(s => Child(s, "actionUrl") is { } url ? Text(url, "url") : null).FirstOrDefault(u => u is not null);
            var details = $"{Capital(Text(r, "priority") ?? "unknown")} priority. {Text(r, "insights")}".Trim();
            return new HealthFinding("Entra: " + (Text(r, "displayName") ?? Text(r, "recommendationType")), WithLink(details, link));
        }).ToList();

        var high = active.Count(r => Same(Text(r, "priority"), "high"));
        return HealthOutcome.Issue($"{Count(active.Count, "active recommendation")}, {high:N0} with high priority. Each is listed below.")
            with { Findings = findings };
    }

    private async Task<HealthOutcome> DefenderRecommendationsAsync()
    {
        var active = (await DefenderList(DefenderApi + "recommendations?$filter=status eq 'Active'"))
            .Where(r => Number(r, "exposedMachinesCount") > 0)
            .OrderByDescending(r => Real(r, "exposureImpact") + Real(r, "configScoreImpact"))
            .ThenByDescending(r => Number(r, "exposedMachinesCount"))
            .ToList();
        if (active.Count == 0)
        {
            return HealthOutcome.Pass("No active security recommendations on onboarded devices.");
        }

        var findings = active.Take(MaxDefenderRecommendations).Select(r =>
        {
            var weaknesses = Number(r, "weaknesses");
            var risks = new List<string>();
            if (weaknesses > 0)
            {
                risks.Add(Count((int)weaknesses, "vulnerability", "vulnerabilities"));
            }
            if (Flag(r, "publicExploit"))
            {
                risks.Add("public exploit");
            }
            if (Flag(r, "activeAlert"))
            {
                risks.Add("active alert");
            }

            var details = $"{Number(r, "exposedMachinesCount"):N0} of {Count((int)Number(r, "totalMachineCount"), "device")} exposed"
                + (risks.Count > 0 ? $": {string.Join(", ", risks)}" : string.Empty)
                + $". {Text(r, "recommendationCategory") ?? "Security"}, fixed by {Lower(Text(r, "remediationType"))}.";
            return new HealthFinding("Defender for Endpoint: " + (Text(r, "recommendationName") ?? Text(r, "id")), details);
        }).ToList();

        var shown = active.Count > MaxDefenderRecommendations ? $"the {MaxDefenderRecommendations} with the most impact are" : "each is";
        return HealthOutcome.Issue($"{Count(active.Count, "active security recommendation")} on onboarded devices; {shown} listed below.")
            with { Findings = findings };
    }

    private static string WithLink(string details, string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? $"{details} Fix: {uri}" : details;

    /// <summary>A value such as ConfigurationChange as lower-case words: configuration change.</summary>
    private static string Lower(string? text) =>
        string.IsNullOrEmpty(text) ? "unknown" : string.Concat(text.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + c : c.ToString())).ToLowerInvariant();

    private static string Capital(string text) =>
        text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.InvariantCulture) + text[1..];
}
