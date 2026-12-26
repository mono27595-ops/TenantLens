using System;
using System.Collections.Generic;
using System.Linq;

namespace TenantLens.Services;

// Which products each check needs. Checks not listed need only Entra ID.
public sealed partial class HealthCheckService
{
    private static readonly Dictionary<string, string[]> Requires = new(StringComparer.Ordinal)
    {
        ["Apple push certificate (APNs)"] = new[] { Products.Intune },
        ["Apple enrollment tokens (ADE)"] = new[] { Products.Intune },
        ["Apple VPP tokens"] = new[] { Products.Intune },
        ["Entra Connect / Cloud Sync: last sync"] = new[] { Products.EntraConnect },
        ["Entra Connect / Cloud Sync: object errors"] = new[] { Products.EntraConnect },
        ["Password hash sync"] = new[] { Products.EntraConnect },
        ["Intune certificate connectors (NDES/PKCS)"] = new[] { Products.Intune },
        ["Intune connector for Active Directory (hybrid Autopilot)"] = new[] { Products.Intune },
        ["Managed Google Play"] = new[] { Products.Intune },
        ["Mobile Threat Defense connectors"] = new[] { Products.Intune },
        ["Device management partners"] = new[] { Products.Intune },

        ["Permanent privileged role assignments"] = new[] { Products.EntraP2 },
        ["Users without MFA"] = new[] { Products.EntraP1 },
        ["Admins without MFA"] = new[] { Products.EntraP1 },
        ["Users with only SMS or voice MFA"] = new[] { Products.EntraP1 },
        ["Risky users"] = new[] { Products.EntraP2 },
        ["Risky service principals"] = new[] { Products.WorkloadId },
        ["Stale users (no sign-in for 90 days)"] = new[] { Products.EntraP1 },
        ["Stale guests (no sign-in for 90 days)"] = new[] { Products.EntraP1 },
        ["Dynamic group processing"] = new[] { Products.EntraP1 },

        // Conditional Access and role-assignable groups need Entra ID P1; risk conditions need P2.
        ["Admin roles given to groups"] = new[] { Products.EntraP1 },
        ["Phishing-resistant MFA for admins"] = new[] { Products.EntraP1 },
        ["Device code sign-in blocked"] = new[] { Products.EntraP1 },
        ["User risk policy"] = new[] { Products.EntraP2 },
        ["Sign-in risk policy"] = new[] { Products.EntraP2 },

        ["Noncompliant devices"] = new[] { Products.Intune },
        ["Devices without a compliance policy"] = new[] { Products.Intune },
        ["Devices not checked in for 30 days"] = new[] { Products.Intune },
        ["BitLocker encryption"] = new[] { Products.Intune },
        ["BitLocker recovery keys stored in Entra ID"] = new[] { Products.Intune },
        ["Windows LAPS coverage"] = new[] { Products.Intune },
        ["Windows 10 devices"] = new[] { Products.Intune },
        ["Duplicate devices"] = new[] { Products.Intune },
        ["Autopilot failures in the last 30 days"] = new[] { Products.Intune },
        ["Unassigned policies and profiles"] = new[] { Products.Intune },

        ["Open incidents"] = new[] { Products.DefenderXdr },
        ["Windows devices not onboarded to Defender"] = new[] { Products.DefenderEndpoint, Products.Intune },
        ["Defender sensors with problems"] = new[] { Products.DefenderEndpoint },
        ["Exploited critical vulnerabilities"] = new[] { Products.DefenderEndpoint },
        ["Defender for Identity sensors"] = new[] { Products.DefenderIdentity },

        ["SPF records"] = new[] { Products.Exchange },
        ["DMARC records"] = new[] { Products.Exchange },
        ["DKIM records for Exchange Online"] = new[] { Products.Exchange },

        ["Tenant sharing level"] = new[] { Products.SharePoint },

        ["Defender for Endpoint security recommendations"] = new[] { Products.DefenderEndpoint },
    };

    /// <summary>The check names that need products, so a test can make sure each one exists.</summary>
    internal static IEnumerable<string> ProductBoundChecks => Requires.Keys;

    /// <summary>The names of all checks, for that test.</summary>
    internal IEnumerable<string> CheckNames => AllChecks().Select(c => c.Name);

    private static bool Available(Check check, IReadOnlyCollection<string>? products) =>
        products is null || !Requires.TryGetValue(check.Name, out var needed) || Products.Covers(products, needed);

    /// <summary>The areas that have at least one check for the products, for the area options.</summary>
    public IReadOnlyList<string> AreasFor(IReadOnlyCollection<string>? products) =>
        Areas.Where(a => AllChecks().Any(c => c.Area == a && Available(c, products))).ToList();
}
