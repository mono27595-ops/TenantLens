using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using static TenantLens.Services.CheckHelpers;

namespace TenantLens.Services;

// Email authentication records in public DNS.
public sealed partial class HealthCheckService
{
    private const string AreaEmail = "Email DNS records";

    private IEnumerable<Check> EmailDnsChecks()
    {
        yield return new Check(AreaEmail, "SPF records", "Domain.Read.All", SpfAsync);
        yield return new Check(AreaEmail, "DMARC records", "Domain.Read.All", DmarcAsync);
        yield return new Check(AreaEmail, "DKIM records for Exchange Online", "Domain.Read.All", DkimAsync);
    }

    /// <summary>The tenant's own verified domains; the onmicrosoft.com ones are run by Microsoft.</summary>
    private async Task<List<JsonElement>> OwnDomainsAsync() =>
        (await DomainsAsync()).Where(d => Flag(d, "isVerified") && !(Text(d, "id") ?? string.Empty).EndsWith(".onmicrosoft.com", StringComparison.OrdinalIgnoreCase)).ToList();

    private static string Name(JsonElement domain) => Text(domain, "id") ?? "?";

    private async Task<HealthOutcome> DnsCheckAsync(Func<string, string?> problem, string pass)
    {
        var domains = await OwnDomainsAsync();
        if (domains.Count == 0)
        {
            return HealthOutcome.NotApplicable("No custom domains; the onmicrosoft.com domain is run by Microsoft.");
        }

        var problems = await Task.Run(() => domains.Select(d => problem(Name(d)) is { } p ? $"{Name(d)} ({p})" : null).OfType<string>().ToList(), _ct);
        return problems.Count == 0
            ? HealthOutcome.Pass($"{pass} ({Count(domains.Count, "domain")}).")
            : HealthOutcome.Issue($"{Names(problems)}. Unused domains also need records that reject all mail, so they cannot be spoofed.");
    }

    private Task<HealthOutcome> SpfAsync() => DnsCheckAsync(domain =>
    {
        var spf = _dns.Txt(domain).Where(t => t.StartsWith("v=spf1", StringComparison.OrdinalIgnoreCase)).ToList();
        return spf.Count switch
        {
            0 => "no SPF record",
            > 1 => "more than one SPF record, which makes SPF fail",
            _ when spf[0].TrimEnd().EndsWith("+all", StringComparison.OrdinalIgnoreCase) => "SPF allows every server (+all)",
            _ => null
        };
    }, "Every domain has one SPF record");

    private Task<HealthOutcome> DmarcAsync() => DnsCheckAsync(domain =>
    {
        var dmarc = _dns.Txt("_dmarc." + domain).FirstOrDefault(t => t.StartsWith("v=DMARC1", StringComparison.OrdinalIgnoreCase));
        if (dmarc is null)
        {
            return "no DMARC record";
        }

        var policy = dmarc.Split(';').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("p=", StringComparison.OrdinalIgnoreCase))?[2..].Trim();
        return Same(policy, "reject") || Same(policy, "quarantine") ? null : $"DMARC policy is {policy ?? "missing"}, so spoofed mail is still delivered";
    }, "Every domain has a DMARC policy of quarantine or reject");

    private async Task<HealthOutcome> DkimAsync()
    {
        var mailDomains = (await OwnDomainsAsync()).Where(d => Strings(d, "supportedServices").Contains("Email", StringComparer.OrdinalIgnoreCase)).ToList();
        if (mailDomains.Count == 0)
        {
            return HealthOutcome.NotApplicable("No custom domain is set up for email.");
        }

        // Exchange Online signs with two selectors, published as CNAME records that point to the tenant.
        var missing = await Task.Run(() => mailDomains.Select(Name)
            .Where(d => _dns.Cname("selector1._domainkey." + d) is null || _dns.Cname("selector2._domainkey." + d) is null).ToList(), _ct);
        return missing.Count == 0
            ? HealthOutcome.Pass($"Both DKIM selector records exist for {Count(mailDomains.Count, "mail domain")}. Whether signing is turned on is set in Exchange Online.")
            : HealthOutcome.Issue($"DKIM selector records missing for: {Names(missing)}. Without them Exchange Online cannot sign mail with the domain.");
    }
}
