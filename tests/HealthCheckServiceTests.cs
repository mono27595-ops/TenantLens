using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Models;
using TenantLens.Services;
using TenantLens.Tests.Fakes;
using Xunit;

namespace TenantLens.Tests;

public class HealthCheckServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private const string Empty = """{"value":[]}""";

    private static string V(params string[] items) => $$$"""{"value":[{{{string.Join(",", items)}}}]}""";

    /// <summary>A tenant where everything is set up well. Tests change single answers to make a check fail.</summary>
    private sealed class Tenant
    {
        // URL part to answer; the first matching part wins, so the more specific ones come first.
        public Dictionary<string, string> Answers { get; } = new()
        {
            // Connectors and expiring items
            ["applications?$select=displayName,passwordCredentials"] = V("""{"displayName":"Payroll","passwordCredentials":[{"endDateTime":"2027-12-01T00:00:00Z"}],"keyCredentials":[]}"""),
            ["preferredSingleSignOnMode eq 'saml'"] = V("""{"displayName":"Salesforce","preferredTokenSigningKeyEndDateTime":"2027-06-01T00:00:00Z"}"""),
            ["applePushNotificationCertificate"] = """{"expirationDateTime":"2027-10-01T00:00:00Z"}""",
            ["depOnboardingSettings"] = V("""{"tokenName":"ADE","tokenExpirationDateTime":"2027-05-01T00:00:00Z"}"""),
            ["vppTokens"] = V("""{"organizationName":"Contoso","state":"valid","expirationDateTime":"2027-05-01T00:00:00Z"}"""),
            ["organization?$select"] = V("""{"id":"tenant-1","onPremisesSyncEnabled":true,"onPremisesLastSyncDateTime":"2026-12-12T11:30:00Z","technicalNotificationMails":["it@contoso.com"],"securityComplianceNotificationMails":["sec@contoso.com"]}"""),
            ["users?$filter=onPremisesSyncEnabled eq true"] = V("""{"displayName":"Synced","onPremisesProvisioningErrors":[]}"""),
            ["directory/onPremisesSynchronization"] = V("""{"features":{"passwordSyncEnabled":true}}"""),
            ["ndesConnectors"] = V("""{"displayName":"NDES-1","state":"active","lastConnectionDateTime":"2026-12-12T08:00:00Z"}"""),
            ["androidManagedStoreAccountEnterpriseSettings"] = """{"bindStatus":"bound","lastAppSyncStatus":"success"}""",
            ["mobileThreatDefenseConnectors"] = V("""{"id":"mtd","partnerState":"enabled"}"""),
            ["domains?$select"] = V("""{"id":"contoso.com","isVerified":true,"supportedServices":["Email"]}""", """{"id":"contoso.onmicrosoft.com","isVerified":true,"supportedServices":["Email"]}"""),

            // Identity
            ["roleAssignmentScheduleInstances"] = V(
                """{"principalId":"u1","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10","assignmentType":"Assigned"}""",
                """{"principalId":"u2","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10","assignmentType":"Assigned"}""",
                """{"principalId":"u3","roleDefinitionId":"29232cdf-9323-42fd-ade2-1d097af3e4de","assignmentType":"Activated","endDateTime":"2026-12-12T20:00:00Z"}"""),
            ["roleEligibilitySchedules"] = V("""{"principalId":"u4"}"""),
            ["roleManagement/directory/roleAssignments?"] = V(
                """{"principalId":"u1","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10"}""",
                """{"principalId":"u2","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10"}""",
                """{"principalId":"u3","roleDefinitionId":"29232cdf-9323-42fd-ade2-1d097af3e4de"}""",
                """{"principalId":"sp1","roleDefinitionId":"29232cdf-9323-42fd-ade2-1d097af3e4de"}"""),
            ["users/u1?"] = """{"displayName":"Admin One","accountEnabled":true,"onPremisesSyncEnabled":null}""",
            ["users/u2?"] = """{"displayName":"Admin Two","accountEnabled":true}""",
            ["users/u3?"] = """{"displayName":"Exchange Admin","accountEnabled":true}""",
            ["userRegistrationDetails"] = V(
                """{"userPrincipalName":"a@contoso.com","userType":"member","isAdmin":true,"isMfaRegistered":true,"methodsRegistered":["microsoftAuthenticatorPush"]}""",
                """{"userPrincipalName":"b@contoso.com","userType":"member","isAdmin":false,"isMfaRegistered":true,"methodsRegistered":["mobilePhone","fido2"]}""",
                """{"userPrincipalName":"guest@fabrikam.com","userType":"guest","isAdmin":false,"isMfaRegistered":false,"methodsRegistered":[]}"""),
            ["identitySecurityDefaultsEnforcementPolicy"] = """{"isEnabled":false}""",
            ["conditionalAccess/policies"] = V(
                """{"displayName":"Require MFA","state":"enabled","conditions":{"users":{"includeUsers":["All"]},"applications":{"includeApplications":["All"]}},"grantControls":{"builtInControls":["mfa"]}}""",
                """{"displayName":"Block legacy","state":"enabled","conditions":{"users":{"includeUsers":["All"]},"applications":{"includeApplications":["All"]},"clientAppTypes":["exchangeActiveSync","other"]},"grantControls":{"builtInControls":["block"]}}""",
                """{"displayName":"Phishing-resistant admins","state":"enabled","conditions":{"users":{"includeUsers":["All"],"excludeUsers":["u1"]},"applications":{"includeApplications":["All"]}},"grantControls":{"authenticationStrength":{"id":"00000000-0000-0000-0000-000000000004"}}}""",
                """{"displayName":"Block device code","state":"enabled","conditions":{"users":{"includeUsers":["All"]},"applications":{"includeApplications":["All"]},"authenticationFlows":{"transferMethods":"deviceCodeFlow,authenticationTransfer"}},"grantControls":{"builtInControls":["block"]}}""",
                """{"displayName":"User risk","state":"enabled","conditions":{"users":{"includeUsers":["All"]},"applications":{"includeApplications":["All"]},"userRiskLevels":["high"]},"grantControls":{"operator":"AND","builtInControls":["mfa","passwordChange"]}}""",
                """{"displayName":"Sign-in risk","state":"enabled","conditions":{"users":{"includeUsers":["All"]},"applications":{"includeApplications":["All"]},"signInRiskLevels":["high","medium"]},"grantControls":{"builtInControls":["mfa"]}}"""),
            ["riskyUsers"] = Empty,
            ["riskyServicePrincipals"] = Empty,
            ["users?$select=id,displayName,userPrincipalName,accountEnabled"] = V("""{"id":"u1","displayName":"Active","userType":"Member","signInActivity":{"lastSignInDateTime":"2026-12-01T00:00:00Z"}}"""),
            ["users?$filter=accountEnabled eq false"] = V("""{"displayName":"Left","assignedLicenses":[]}"""),
            ["policies/authorizationPolicy"] = """{"allowInvitesFrom":"adminsAndGuestInviters","guestUserRoleId":"10dae51f-b6af-4016-8d66-8c2a99b929b3","defaultUserRolePermissions":{"allowedToCreateApps":false,"allowedToCreateTenants":false,"permissionGrantPoliciesAssigned":["ManagePermissionGrantsForSelf.microsoft-user-default-low"]}}""",
            ["crossTenantAccessPolicy/default"] = """{"inboundTrust":{"isMfaAccepted":false,"isCompliantDeviceAccepted":false},"b2bDirectConnectInbound":{"usersAndGroups":{"accessType":"blocked"}}}""",
            ["groupTypes/any(c:c eq 'Unified')"] = V("""{"displayName":"Team","owners":[{"id":"u1"}]}"""),
            ["groupTypes/any(c:c eq 'DynamicMembership')"] = V("""{"displayName":"All staff","membershipRuleProcessingState":"On","membershipRuleProcessingStatus":{"status":"Succeeded"}}"""),
            ["hasMembersWithLicenseErrors"] = Empty,

            // Applications
            ["servicePrincipals?$filter=appId eq '00000003-0000-0000-c000-000000000000'"] = V("""{"id":"graph-sp","appRoles":[{"id":"r1","value":"User.Read.All"},{"id":"r2","value":"Mail.ReadWrite"}]}"""),
            ["servicePrincipals/graph-sp/appRoleAssignedTo"] = V("""{"principalDisplayName":"Tenant Lens","appRoleId":"r1"}"""),
            ["oauth2PermissionGrants"] = V("""{"clientId":"c1","scope":"User.Read openid"}"""),
            ["adminConsentRequestPolicy"] = """{"isEnabled":true}""",
            ["applications?$select=displayName&$expand=owners"] = V("""{"displayName":"Payroll","owners":[{"id":"u1"}]}"""),
            ["servicePrincipalType eq 'Application'"] = V(
                """{"displayName":"Teams","appOwnerOrganizationId":"f8cdef31-a31e-4b4a-93e4-5f571e91255a"}""",
                """{"displayName":"Own app","appOwnerOrganizationId":"tenant-1"}""",
                """{"displayName":"Zoom","appOwnerOrganizationId":"other","verifiedPublisher":{"verifiedPublisherId":"123"}}"""),
            ["auditLogs/directoryAudits"] = V("""{"activityDisplayName":"Add owner to application","targetResources":[{"displayName":"Payroll"}]}"""),

            // Intune
            ["osVersion,complianceState"] = V("""{"deviceName":"PC1","operatingSystem":"Windows","osVersion":"10.0.26100.1","complianceState":"compliant","lastSyncDateTime":"2026-12-11T00:00:00Z","isEncrypted":true,"azureADDeviceId":"d1","serialNumber":"SN-1"}"""),
            ["deviceManagement?$select=settings"] = """{"settings":{"secureByDefault":true}}""",
            ["bitlocker/recoveryKeys"] = V("""{"id":"k1","deviceId":"d1"}"""),
            ["deviceLocalCredentials"] = V("""{"id":"d1","deviceName":"PC1"}"""),
            ["autopilotEvents"] = Empty,
            ["deviceCompliancePolicies"] = V("""{"displayName":"Windows compliance","assignments":[{"id":"a"}]}"""),
            ["configurationPolicies"] = V("""{"name":"Baseline","assignments":[{"id":"a"}]}"""),

            // Defender
            ["security/incidents"] = Empty,
            ["api/machines"] = V("""{"aadDeviceId":"d1","computerDnsName":"pc1","healthStatus":"Active"}"""),
            ["api/vulnerabilities"] = V("""{"id":"CVE-1","exposedMachines":3,"publicExploit":false}"""),
            ["identities/sensors"] = V("""{"displayName":"DC1","healthStatus":"healthy"}"""),
            ["secureScores"] = V(
                """{"createdDateTime":"2026-12-12T00:00:00Z","currentScore":80,"maxScore":100,"controlScores":[{"controlName":"MFARegistrationV2","score":9}]}""",
                """{"createdDateTime":"2026-11-12T00:00:00Z","currentScore":70,"maxScore":100}"""),

            ["secureScoreControlProfiles"] = V("""{"id":"MFARegistrationV2","title":"Ensure all users can complete MFA","maxScore":9}"""),

            // SharePoint, licensing and service
            ["admin/sharepoint/settings"] = """{"sharingCapability":"externalUserSharingOnly"}""",
            ["subscribedSkus"] = V(
                """{"skuPartNumber":"SPE_E3","capabilityStatus":"Enabled","consumedUnits":10,"prepaidUnits":{"enabled":10}}""",
                """{"skuPartNumber":"FLOW_FREE","capabilityStatus":"Enabled","consumedUnits":3,"prepaidUnits":{"enabled":10000}}"""),
            ["directory/subscriptions"] = V("""{"skuPartNumber":"SPE_E3","status":"Enabled","isTrial":false}"""),
            ["serviceAnnouncement/issues"] = V("""{"service":"Exchange Online","title":"Advice","classification":"advisory"}"""),
            ["serviceAnnouncement/messages"] = V("""{"title":"Later change","actionRequiredByDateTime":"2027-06-01T00:00:00Z"}"""),
        };

        public FakeDns Dns { get; } = new()
        {
            Txt = { ["contoso.com"] = new() { "MS=ms123", "v=spf1 include:spf.protection.outlook.com -all" }, ["_dmarc.contoso.com"] = new() { "v=DMARC1; p=reject" } },
            Cnames = { "selector1._domainkey.contoso.com", "selector2._domainkey.contoso.com" }
        };

        public FakeGraph Graph { get; } = new();

        public IReadOnlyCollection<string>? UsedProducts { get; init; }

        public async Task<Dictionary<string, HealthCheckItem>> RunAsync(IProgress<int>? progress = null, IReadOnlyCollection<string>? areas = null)
        {
            foreach (var (part, json) in Answers)
            {
                Graph.Get(part, json);
            }
            Graph.Get("https://", Empty);

            var service = new HealthCheckService((resource, _) => Task.FromResult("token:" + resource), Graph.Client(), Dns) { UsedProducts = UsedProducts };
            return (await service.RunAsync(Now, progress, CancellationToken.None, areas)).ToDictionary(i => i.Check);
        }
    }

    internal sealed class FakeDns : IDnsLookup
    {
        public Dictionary<string, List<string>> Txt { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Cnames { get; } = new(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<string> IDnsLookup.Txt(string name) => Txt.TryGetValue(name, out var records) ? records : new List<string>();
        public string? Cname(string name) => Cnames.Contains(name) ? "target.example" : null;
    }

    private static readonly string[] NotSetUpInHealthyTenant =
    {
        "Intune connector for Active Directory (hybrid Autopilot)",
        "Device management partners",
    };

    [Fact]
    public async Task A_well_configured_tenant_passes()
    {
        var results = await new Tenant().RunAsync();

        foreach (var (name, item) in results)
        {
            var expected = NotSetUpInHealthyTenant.Contains(name) ? "n/a" : "Pass";
            Assert.True(expected == item.Result, $"{name}: {item.Result}: {item.Details}");
            Assert.False(string.IsNullOrWhiteSpace(item.Area));
            Assert.False(string.IsNullOrWhiteSpace(item.Details));
            Assert.False(string.IsNullOrWhiteSpace(item.Needs));
        }
    }

    [Fact]
    public async Task Problems_are_reported_as_issues()
    {
        var tenant = new Tenant();
        var a = tenant.Answers;
        a["applications?$select=displayName,passwordCredentials"] = V("""{"displayName":"Payroll","passwordCredentials":[{"endDateTime":"2027-01-01T00:00:00Z"}],"keyCredentials":[{"endDateTime":"2026-01-01T00:00:00Z"}]}""");
        a["preferredSingleSignOnMode eq 'saml'"] = V("""{"displayName":"Salesforce","preferredTokenSigningKeyEndDateTime":"2026-12-20T00:00:00Z"}""");
        a["applePushNotificationCertificate"] = """{"expirationDateTime":"2026-12-01T00:00:00Z"}""";
        a["depOnboardingSettings"] = V("""{"tokenName":"ADE","tokenExpirationDateTime":"2027-01-01T00:00:00Z"}""");
        a["vppTokens"] = V("""{"organizationName":"Contoso","state":"invalid","expirationDateTime":"2027-05-01T00:00:00Z"}""");
        a["organization?$select"] = V("""{"id":"tenant-1","onPremisesSyncEnabled":true,"onPremisesLastSyncDateTime":"2026-12-11T00:00:00Z","technicalNotificationMails":[],"securityComplianceNotificationMails":[]}""");
        a["users?$filter=onPremisesSyncEnabled eq true"] = V("""{"displayName":"Duplicate","onPremisesProvisioningErrors":[{"category":"PropertyConflict"}]}""");
        a["directory/onPremisesSynchronization"] = V("""{"features":{"passwordSyncEnabled":false}}""");
        a["ndesConnectors"] = V("""{"displayName":"NDES-1","state":"inactive","lastConnectionDateTime":"2026-11-01T00:00:00Z"}""");
        a["domainJoinConnectors"] = V("""{"displayName":"ODJ-1","state":"active"}""");
        a["androidManagedStoreAccountEnterpriseSettings"] = """{"bindStatus":"bound","lastAppSyncStatus":"credentialsNotValid"}""";
        a["mobileThreatDefenseConnectors"] = V("""{"id":"mtd","partnerState":"unresponsive"}""");
        a["deviceManagementPartners"] = V("""{"displayName":"Jamf","partnerState":"rejected"}""");
        a["domains?$select"] = V("""{"id":"contoso.com","isVerified":true,"supportedServices":["Email"]}""", """{"id":"old.com","isVerified":false}""", """{"id":"fabrikam.com","isVerified":true,"supportedServices":["Email"]}""");

        a["roleAssignmentScheduleInstances"] = V(
            """{"principalId":"u1","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10","assignmentType":"Assigned"}""",
            """{"principalId":"u2","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10","assignmentType":"Assigned"}""",
            """{"principalId":"u3","roleDefinitionId":"29232cdf-9323-42fd-ade2-1d097af3e4de","assignmentType":"Assigned"}""");
        a["roleManagement/directory/roleAssignments?"] = V(
            """{"principalId":"u1","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10"}""",
            """{"principalId":"u3","roleDefinitionId":"29232cdf-9323-42fd-ade2-1d097af3e4de"}""");
        a["users/u3?"] = """{"displayName":"Exchange Admin","accountEnabled":false,"onPremisesSyncEnabled":true}""";
        a["userRegistrationDetails"] = V(
            """{"userPrincipalName":"a@contoso.com","userType":"member","isAdmin":true,"isMfaRegistered":false,"methodsRegistered":[]}""",
            """{"userPrincipalName":"b@contoso.com","userType":"member","isAdmin":false,"isMfaRegistered":true,"methodsRegistered":["mobilePhone"]}""");
        a["conditionalAccess/policies"] = V("""{"displayName":"Pilot MFA","state":"enabledForReportingButNotEnforced","conditions":{"users":{"includeUsers":["All"]}},"grantControls":{"builtInControls":["mfa"]}}""");
        a["riskyUsers"] = V("""{"userPrincipalName":"a@contoso.com","riskLevel":"high"}""");
        a["riskyServicePrincipals"] = V("""{"displayName":"Old app","riskLevel":"medium"}""");
        a["users?$select=id,displayName,userPrincipalName,accountEnabled"] = V(
            """{"id":"s1","displayName":"Stale","userType":"Member","signInActivity":{"lastSignInDateTime":"2026-01-01T00:00:00Z"}}""",
            """{"id":"s2","displayName":"Stale guest","userType":"Guest","signInActivity":{"lastSignInDateTime":"2026-01-01T00:00:00Z"}}""");
        a["v1.0/devices?"] = V("""{"id":"e1","displayName":"OLD-PC","approximateLastSignInDateTime":"2026-01-01T00:00:00Z"}""");
        a["users?$filter=accountEnabled eq false"] = V("""{"displayName":"Left","assignedLicenses":[{"skuId":"x"}]}""");
        a["policies/authorizationPolicy"] = """{"allowInvitesFrom":"everyone","guestUserRoleId":"a0b1b346-4d3e-4e8b-98f8-753987be4970","defaultUserRolePermissions":{"allowedToCreateApps":true,"allowedToCreateTenants":true,"permissionGrantPoliciesAssigned":["ManagePermissionGrantsForSelf.microsoft-user-default-legacy"]}}""";
        a["crossTenantAccessPolicy/default"] = """{"inboundTrust":{"isMfaAccepted":true,"isCompliantDeviceAccepted":true},"b2bDirectConnectInbound":{"usersAndGroups":{"accessType":"allowed"}}}""";
        a["crossTenantAccessPolicy/partners"] = V("""{"tenantId":"partner-1"}""");
        // Global Administrator through a group whose owner can add anyone.
        a["roleManagement/directory/roleAssignments?"] = V(
            """{"principalId":"u1","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10"}""",
            """{"principalId":"grp1","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10"}""");
        tenant.Graph.On(r => r.Url.Contains("users/grp1", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "Not found"));
        a["groups/grp1?"] = """{"id":"grp1","displayName":"Tier 0 admins"}""";
        a["groups/grp1/transitiveMembers"] = V("""{"id":"m1","displayName":"Member One","accountEnabled":false,"onPremisesSyncEnabled":true}""", """{"id":"u1","displayName":"Admin One","accountEnabled":true}""",
            """{"id":"m2","displayName":"Member Two","accountEnabled":true}""", """{"id":"m3","displayName":"Member Three","accountEnabled":true}""",
            """{"id":"m4","displayName":"Member Four","accountEnabled":true}""");
        a["groups/grp1/owners"] = V("""{"displayName":"Helpdesk Joe"}""");
        a["groupTypes/any(c:c eq 'Unified')"] = V("""{"displayName":"Old team","owners":[]}""");
        a["groupTypes/any(c:c eq 'DynamicMembership')"] = V("""{"displayName":"Broken","membershipRuleProcessingState":"On","membershipRuleProcessingStatus":{"status":"Failed"}}""");
        a["hasMembersWithLicenseErrors"] = V("""{"displayName":"Licensed staff"}""");

        a["servicePrincipals/graph-sp/appRoleAssignedTo"] = V("""{"principalDisplayName":"Mail tool","appRoleId":"r2"}""");
        a["oauth2PermissionGrants"] = V("""{"clientId":"c1","scope":"Directory.ReadWrite.All User.Read"}""");
        a["servicePrincipals/c1?"] = """{"displayName":"Admin tool"}""";
        a["adminConsentRequestPolicy"] = """{"isEnabled":false}""";
        a["applications?$select=displayName&$expand=owners"] = V("""{"displayName":"Orphan","owners":[]}""");
        a["servicePrincipalType eq 'Application'"] = V("""{"displayName":"Shady","appOwnerOrganizationId":"other"}""");
        a["auditLogs/directoryAudits"] = V("""{"activityDisplayName":"Update application – Certificates and secrets management ","targetResources":[{"displayName":"Payroll"}]}""");

        a["osVersion,complianceState"] = V(
            """{"deviceName":"PC1","operatingSystem":"Windows","osVersion":"10.0.19045.1","complianceState":"noncompliant","lastSyncDateTime":"2026-10-01T00:00:00Z","isEncrypted":false,"azureADDeviceId":"d1","serialNumber":"SN-1"}""",
            """{"deviceName":"PC2","operatingSystem":"Windows","osVersion":"10.0.26100.1","complianceState":"compliant","lastSyncDateTime":"2026-12-11T00:00:00Z","isEncrypted":true,"azureADDeviceId":"d2","serialNumber":"SN-1"}""");
        a["deviceManagement?$select=settings"] = """{"settings":{"secureByDefault":false}}""";
        a["bitlocker/recoveryKeys"] = Empty;
        a["autopilotEvents"] = V("""{"deploymentState":"failure","eventDateTime":"2026-12-01T00:00:00Z","deviceSerialNumber":"SN-9"}""");
        a["deviceCompliancePolicies"] = V("""{"displayName":"Unused","assignments":[]}""");

        a["security/incidents"] = V(
            """{"displayName":"Ransomware","severity":"high","createdDateTime":"2026-11-12T00:00:00Z"}""",
            """{"displayName":"Phish","severity":"low","createdDateTime":"2026-12-10T00:00:00Z","assignedTo":"sec@contoso.com"}""");
        a["api/machines"] = V("""{"aadDeviceId":"d2","computerDnsName":"pc2","healthStatus":"ImpairedCommunication"}""", """{"aadDeviceId":"d9","healthStatus":"Inactive"}""");
        a["api/vulnerabilities"] = V("""{"id":"CVE-2","exposedMachines":5,"publicExploit":true}""");
        a["identities/sensors"] = V("""{"displayName":"DC1","healthStatus":"notHealthyHigh"}""");
        a["secureScores"] = V(
            """{"createdDateTime":"2026-12-12T00:00:00Z","currentScore":30,"maxScore":100,"controlScores":[{"controlName":"MFARegistrationV2","score":0},{"controlName":"AdminMFAV2","score":5},{"controlName":"BlockLegacyAuthentication","score":0},{"controlName":"OldControl","score":0}]}""",
            """{"createdDateTime":"2026-11-12T00:00:00Z","currentScore":40,"maxScore":100}""");
        a["secureScoreControlProfiles"] = V(
            """{"id":"AdminMFAV2","title":"Require MFA for administrative roles","maxScore":10,"rank":1,"service":"Microsoft Entra ID","userImpact":"Low","implementationCost":"Low","actionUrl":"https://security.microsoft.com/securescore?id=AdminMFAV2"}""",
            """{"id":"MFARegistrationV2","title":"Ensure all users can complete MFA","maxScore":9,"rank":2,"service":"Microsoft Entra ID","userImpact":"Moderate","implementationCost":"Moderate","actionUrl":"javascript:alert(1)"}""",
            """{"id":"BlockLegacyAuthentication","title":"Block legacy authentication","maxScore":8,"controlStateUpdates":[{"state":"Default","updatedDateTime":"2026-01-01T00:00:00Z"},{"state":"ThirdParty","updatedDateTime":"2026-06-01T00:00:00Z"}]}""",
            """{"id":"OldControl","title":"Retired","maxScore":5,"deprecated":true}""");
        a["directory/recommendations"] = V(
            """{"displayName":"Convert from per-user MFA to Conditional Access MFA","status":"active","priority":"medium","insights":"13 users use per-user MFA.","actionSteps":[{"stepNumber":2,"actionUrl":{"url":"https://learn.microsoft.com/mfa"}},{"stepNumber":1,"actionUrl":{"url":"https://entra.microsoft.com/ca"}}]}""",
            """{"displayName":"Remove unused apps","status":"completedBySystem","priority":"high"}""");
        a["api/recommendations"] = V(
            """{"recommendationName":"Turn on firewall","exposedMachinesCount":4,"totalMachineCount":10,"weaknesses":0,"configScoreImpact":0.5,"recommendationCategory":"Network","remediationType":"ConfigurationChange"}""",
            """{"recommendationName":"Update Microsoft Edge","exposedMachinesCount":3,"totalMachineCount":10,"weaknesses":12,"publicExploit":true,"activeAlert":true,"exposureImpact":1.5,"recommendationCategory":"Application","remediationType":"Update"}""",
            """{"recommendationName":"Fixed everywhere","exposedMachinesCount":0,"totalMachineCount":10}""");

        a["admin/sharepoint/settings"] = """{"sharingCapability":"externalUserAndGuestSharing"}""";
        a["subscribedSkus"] = V("""{"skuPartNumber":"SPE_E3","capabilityStatus":"Enabled","consumedUnits":7,"prepaidUnits":{"enabled":10}}""");
        a["directory/subscriptions"] = V("""{"skuPartNumber":"SPE_E5","status":"Enabled","isTrial":true,"nextLifecycleDateTime":"2026-12-20T00:00:00Z"}""");
        a["serviceAnnouncement/issues"] = V("""{"service":"Exchange Online","title":"Mail delays","classification":"incident"}""");
        a["serviceAnnouncement/messages"] = V("""{"title":"Retire basic auth","actionRequiredByDateTime":"2027-01-15T00:00:00Z"}""");


        tenant.Dns.Txt["contoso.com"] = new() { "v=spf1 +all" };
        tenant.Dns.Txt["fabrikam.com"] = new() { "v=spf1 -all", "v=spf1 include:x -all" };
        tenant.Dns.Txt["_dmarc.contoso.com"] = new() { "v=DMARC1; p=none" };

        var results = await tenant.RunAsync();

        foreach (var (name, item) in results)
        {
            Assert.True(item.Result == "Issue", $"{name}: {item.Result}: {item.Details}");
        }
        Assert.Contains("Already expired", results["App secrets and certificates"].Details, StringComparison.Ordinal);
        Assert.Contains("1 high", results["Open incidents"].Details, StringComparison.Ordinal);
        Assert.Contains("down 10 points", results["Microsoft Secure Score"].Details, StringComparison.Ordinal);
        Assert.Contains("SPE_E3 (3)", results["Unassigned licences"].Details, StringComparison.Ordinal);
        Assert.Contains("fabrikam.com (more than one SPF record", results["SPF records"].Details, StringComparison.Ordinal);
        Assert.Contains("Admin tool (Directory.ReadWrite.All, delegated)", results["Apps with high-privilege permissions"].Details, StringComparison.Ordinal);

        // Admins through groups are counted and checked one by one.
        Assert.Contains("5 active Global Administrators", results["Global Administrators"].Details, StringComparison.Ordinal);
        Assert.Contains("Tier 0 admins (owners: Helpdesk Joe)", results["Admin roles given to groups"].Details, StringComparison.Ordinal);
        Assert.Contains("Tier 0 admins (Global Administrator; 5 members)", results["Admin roles given to groups"].Details, StringComparison.Ordinal);
        Assert.Contains("Member One (through Tier 0 admins)", results["Disabled accounts with admin roles"].Details, StringComparison.Ordinal);
        Assert.Contains("Member One (through Tier 0 admins)", results["Admin accounts synced from on-premises"].Details, StringComparison.Ordinal);
        Assert.Contains("MFA, compliant devices from every other tenant are trusted", results["Cross-tenant access defaults"].Details, StringComparison.Ordinal);
        Assert.Contains("Teams shared channels", results["Cross-tenant access defaults"].Details, StringComparison.Ordinal);
        Assert.Contains("1 partner tenant has separate settings", results["Cross-tenant access defaults"].Details, StringComparison.Ordinal);
        Assert.Contains("same access to the directory as members", results["Guest user access"].Details, StringComparison.Ordinal);

        // Recommendations: a summary row per source, then one row each, most important first.
        Assert.Equal("2 of 3 improvement actions open, worth 14 points. Each is listed below, most points first. 1 action marked as risk accepted or third party left out.",
            results["Secure Score improvement actions"].Details);
        Assert.Equal("Microsoft Entra ID: 0 of 9 points. User impact moderate, effort moderate.", results["Secure Score: Ensure all users can complete MFA"].Details);
        Assert.Equal("Microsoft Entra ID: 5 of 10 points. User impact low, effort low. Fix: https://security.microsoft.com/securescore?id=AdminMFAV2",
            results["Secure Score: Require MFA for administrative roles"].Details);
        Assert.DoesNotContain("Secure Score: Block legacy authentication", results.Keys);
        Assert.DoesNotContain("Secure Score: Retired", results.Keys);

        Assert.Equal("1 active recommendation, 0 with high priority. Each is listed below.", results["Entra ID recommendations"].Details);
        Assert.Equal("Medium priority. 13 users use per-user MFA. Fix: https://entra.microsoft.com/ca",
            results["Entra: Convert from per-user MFA to Conditional Access MFA"].Details);
        Assert.DoesNotContain("Entra: Remove unused apps", results.Keys);

        Assert.Equal("3 of 10 devices exposed: 12 vulnerabilities, public exploit, active alert. Application, fixed by update.",
            results["Defender for Endpoint: Update Microsoft Edge"].Details);
        Assert.Equal("4 of 10 devices exposed. Network, fixed by configuration change.", results["Defender for Endpoint: Turn on firewall"].Details);
        Assert.DoesNotContain("Defender for Endpoint: Fixed everywhere", results.Keys);

        var rows = results.Values.Where(r => r.Area == "Recommendations").Select(r => r.Check).ToList();
        Assert.Equal(new[]
        {
            "Secure Score improvement actions", "Secure Score: Ensure all users can complete MFA", "Secure Score: Require MFA for administrative roles",
            "Entra ID recommendations", "Entra: Convert from per-user MFA to Conditional Access MFA",
            "Defender for Endpoint security recommendations", "Defender for Endpoint: Update Microsoft Edge", "Defender for Endpoint: Turn on firewall",
        }, rows);
        Assert.All(results.Values.Where(r => r.Check.Contains(": ", StringComparison.Ordinal) && r.Area == "Recommendations"), r => Assert.True(r.IsRecommendation));
        Assert.DoesNotContain(results.Values, r => r.IsRecommendation && r.Area != "Recommendations");
    }

    [Fact]
    public async Task Defender_recommendations_list_only_those_with_the_most_impact()
    {
        var tenant = new Tenant();
        tenant.Answers["api/recommendations"] = V(Enumerable.Range(1, 30)
            .Select(i => $$"""{"recommendationName":"Update app {{i}}","exposedMachinesCount":{{i}},"totalMachineCount":50,"exposureImpact":{{i}}.5}""").ToArray());

        var results = await tenant.RunAsync(areas: new[] { "Recommendations" });

        Assert.StartsWith("30 active security recommendations on onboarded devices; the 25 with the most impact are listed below.",
            results["Defender for Endpoint security recommendations"].Details, StringComparison.Ordinal);
        Assert.Equal(25, results.Values.Count(r => r.Check.StartsWith("Defender for Endpoint: ", StringComparison.Ordinal)));
        Assert.Contains("Defender for Endpoint: Update app 30", results.Keys);
        Assert.DoesNotContain("Defender for Endpoint: Update app 5", results.Keys);
    }

    [Fact]
    public async Task Secure_Score_without_improvement_actions_is_not_applicable()
    {
        var tenant = new Tenant();
        tenant.Answers["secureScores"] = V("""{"createdDateTime":"2026-12-12T00:00:00Z","currentScore":80,"maxScore":100}""");

        var results = await tenant.RunAsync(areas: new[] { "Recommendations" });

        Assert.Equal("n/a", results["Secure Score improvement actions"].Result);
        Assert.Equal("Pass", results["Entra ID recommendations"].Result);
    }

    [Fact]
    public async Task Features_that_are_not_set_up_are_not_applicable()
    {
        var tenant = new Tenant();
        foreach (var part in new[]
        {
            "preferredSingleSignOnMode eq 'saml'", "applePushNotificationCertificate", "depOnboardingSettings", "vppTokens", "ndesConnectors",
            "androidManagedStoreAccountEnterpriseSettings", "mobileThreatDefenseConnectors", "domains?$select", "conditionalAccess/policies",
            "groupTypes/any(c:c eq 'DynamicMembership')", "osVersion,complianceState", "deviceLocalCredentials", "deviceCompliancePolicies",
            "configurationPolicies", "api/machines", "identities/sensors", "secureScores",
        })
        {
            tenant.Answers[part] = Empty;
        }
        tenant.Answers["organization?$select"] = V("""{"id":"tenant-1","onPremisesSyncEnabled":null,"technicalNotificationMails":["it@contoso.com"],"securityComplianceNotificationMails":["s@contoso.com"]}""");
        tenant.Answers["androidManagedStoreAccountEnterpriseSettings"] = """{"bindStatus":"notBound"}""";
        tenant.Answers["applePushNotificationCertificate"] = """{"expirationDateTime":null}""";

        var results = await tenant.RunAsync();

        foreach (var name in new[]
        {
            "SAML signing certificates", "Apple push certificate (APNs)", "Apple enrollment tokens (ADE)", "Apple VPP tokens",
            "Entra Connect / Cloud Sync: last sync", "Entra Connect / Cloud Sync: object errors", "Password hash sync",
            "Intune certificate connectors (NDES/PKCS)", "Managed Google Play", "Mobile Threat Defense connectors",
            "Conditional Access policies in report-only mode", "Dynamic group processing", "Noncompliant devices",
            "Devices not checked in for 30 days", "BitLocker encryption", "BitLocker recovery keys stored in Entra ID", "Windows LAPS coverage",
            "Windows 10 devices", "Unassigned policies and profiles", "Windows devices not onboarded to Defender", "Defender sensors with problems",
            "Defender for Identity sensors", "Microsoft Secure Score", "SPF records", "DMARC records", "DKIM records for Exchange Online",
        })
        {
            Assert.True(results[name].Result == "n/a", $"{name}: {results[name].Result}: {results[name].Details}");
        }
    }

    [Fact]
    public async Task A_missing_permission_or_licence_makes_a_check_not_applicable_and_names_what_it_needs()
    {
        var tenant = new Tenant();
        tenant.Graph.On(r => r.Url.Contains("riskyUsers", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Insufficient privileges to complete the operation."));
        tenant.Graph.On(r => r.Url.Contains("riskyServicePrincipals", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Tenant is not licensed"));
        tenant.Graph.On(r => r.Url.Contains("applePushNotificationCertificate", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "Not found"));
        tenant.Graph.On(r => r.Url.Contains("subscribedSkus", StringComparison.Ordinal), _ => FakeGraph.Json("not json"));
        tenant.Graph.On(r => r.Url.Contains("userRegistrationDetails", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "premium license"));

        var results = await tenant.RunAsync();

        var risky = results["Risky users"];
        Assert.Equal("n/a", risky.Result);
        Assert.StartsWith("Missing permission: IdentityRiskyUser.Read.All", risky.Details, StringComparison.Ordinal);
        // Microsoft's own error text is not shown, only what to do.
        Assert.DoesNotContain("Insufficient privileges", risky.Details, StringComparison.Ordinal);
        Assert.StartsWith("Not licensed", results["Risky service principals"].Details, StringComparison.Ordinal);
        Assert.Equal("Not configured in this tenant.", results["Apple push certificate (APNs)"].Details);
        Assert.StartsWith("Could not be checked", results["Unassigned licences"].Details, StringComparison.Ordinal);
        Assert.Equal("n/a", results["Admins without MFA"].Result);
        Assert.Equal("Pass", results["Global Administrators"].Result);
    }

    [Fact]
    public async Task Checks_for_products_the_tenant_does_not_use_are_skipped_and_not_read()
    {
        var tenant = new Tenant { UsedProducts = new List<string>() };

        var results = await tenant.RunAsync();

        Assert.DoesNotContain("Noncompliant devices", results.Keys);
        Assert.DoesNotContain("Risky users", results.Keys);
        Assert.DoesNotContain("SPF records", results.Keys);
        Assert.DoesNotContain("Tenant sharing level", results.Keys);
        Assert.DoesNotContain("Windows devices not onboarded to Defender", results.Keys);
        Assert.Contains("Global Administrators", results.Keys);
        Assert.Contains("App secrets and certificates", results.Keys);
        Assert.DoesNotContain(tenant.Graph.Requests, r => r.Url.Contains("managedDevices", StringComparison.Ordinal)
            || r.Url.Contains("riskyUsers", StringComparison.Ordinal) || r.Url.Contains("securitycenter", StringComparison.Ordinal)
            || r.Url.Contains("admin/sharepoint", StringComparison.Ordinal));
        // Stale users need sign-in data (Entra ID P1), so the stale check reads no sign-in activity either.
        Assert.DoesNotContain(tenant.Graph.Requests, r => r.Url.Contains("signInActivity", StringComparison.Ordinal));
    }

    [Fact]
    public void Areas_without_checks_for_the_products_are_not_offered_and_every_product_bound_check_exists()
    {
        var service = new HealthCheckService((_, _) => Task.FromResult(""), new HttpClient(), new FakeDns());

        var areas = service.AreasFor(new List<string>());

        Assert.DoesNotContain("Intune and devices", areas);
        Assert.DoesNotContain("Email DNS records", areas);
        Assert.Contains("Identity", areas);
        Assert.Equal(HealthCheckService.Areas, service.AreasFor(null));
        // Every check named in the product table must be a real check, or a renamed check would lose its product.
        var names = service.CheckNames.ToList();
        Assert.All(HealthCheckService.ProductBoundChecks, name => Assert.Contains(name, names));
    }

    [Fact]
    public async Task Security_defaults_count_as_MFA_and_legacy_authentication_blocking()
    {
        var tenant = new Tenant();
        tenant.Answers["identitySecurityDefaultsEnforcementPolicy"] = """{"isEnabled":true}""";
        tenant.Answers["conditionalAccess/policies"] = Empty;

        var results = await tenant.RunAsync();

        Assert.Equal("Pass", results["MFA required for all users"].Result);
        Assert.Equal("Pass", results["Legacy authentication blocked"].Result);
        Assert.Contains("Security defaults", results["MFA required for all users"].Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_PIM_permanent_roles_are_not_applicable_and_Global_Administrators_are_still_counted()
    {
        var tenant = new Tenant();
        tenant.Graph.On(r => r.Url.Contains("roleAssignmentScheduleInstances", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.BadRequest, "AadPremiumLicenseRequired"));
        tenant.Graph.On(r => r.Url.Contains("roleEligibilitySchedules", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.BadRequest, "AadPremiumLicenseRequired"));
        tenant.Answers["roleManagement/directory/roleAssignments?"] = V(Enumerable.Range(1, 6)
            .Select(i => $$$"""{"principalId":"u{{{i}}}","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10"}""").ToArray());

        var results = await tenant.RunAsync();

        Assert.Equal("n/a", results["Permanent privileged role assignments"].Result);
        var admins = results["Global Administrators"];
        Assert.Equal("Issue", admins.Result);
        Assert.Contains("6 active Global Administrators", admins.Details, StringComparison.Ordinal);
        Assert.Contains("PIM eligibility could not be read", admins.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Admin_accounts_that_cannot_be_read_are_not_applicable_and_never_a_pass()
    {
        var tenant = new Tenant();
        tenant.Graph.On(r => r.Url.Contains("users/u1?", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Insufficient privileges to complete the operation."));

        var results = await tenant.RunAsync(areas: new[] { "Identity" });

        var disabled = results.Values.Single(r => r.Check.StartsWith("Disabled accounts with admin roles", StringComparison.Ordinal));
        Assert.Equal("n/a", disabled.Result);
        Assert.StartsWith("Missing permission", disabled.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task High_privilege_apps_include_mail_reading_and_Exchange_and_SharePoint_permissions()
    {
        var tenant = new Tenant();
        var a = tenant.Answers;
        a["servicePrincipals?$filter=appId eq '00000003-0000-0000-c000-000000000000'"] = V("""{"id":"graph-sp","appRoles":[{"id":"r1","value":"User.Read.All"},{"id":"r3","value":"Mail.Read"}]}""");
        a["servicePrincipals/graph-sp/appRoleAssignedTo"] = V("""{"principalDisplayName":"Mail archiver","appRoleId":"r3"}""");
        a["servicePrincipals?$filter=appId eq '00000002-0000-0ff1-ce00-000000000000'"] = V("""{"id":"exo-sp","appRoles":[{"id":"e1","value":"full_access_as_app"}]}""");
        a["servicePrincipals/exo-sp/appRoleAssignedTo"] = V("""{"principalDisplayName":"Old EWS tool","appRoleId":"e1"}""");
        a["servicePrincipals?$filter=appId eq '00000003-0000-0ff1-ce00-000000000000'"] = V("""{"id":"spo-sp","appRoles":[{"id":"s1","value":"Sites.FullControl.All"}]}""");
        a["servicePrincipals/spo-sp/appRoleAssignedTo"] = V("""{"principalDisplayName":"Backup","appRoleId":"s1"}""");
        // Delegated Mail.Read reads only the signed-in user's own mail, so it is not high privilege.
        a["oauth2PermissionGrants"] = V("""{"clientId":"c1","scope":"Mail.Read User.Read"}""");

        var apps = (await tenant.RunAsync(areas: new[] { "Applications and consent" }))["Apps with high-privilege permissions"];

        Assert.Equal("Issue", apps.Result);
        Assert.Contains("Mail archiver (Mail.Read)", apps.Details, StringComparison.Ordinal);
        Assert.Contains("Old EWS tool (Exchange Online full_access_as_app)", apps.Details, StringComparison.Ordinal);
        Assert.Contains("Backup (SharePoint Sites.FullControl.All)", apps.Details, StringComparison.Ordinal);
        Assert.DoesNotContain("delegated", apps.Details, StringComparison.Ordinal);
        Assert.Contains("RBAC for Applications", apps.Details, StringComparison.Ordinal);
    }

    private static string MfaPolicy(string name, string users, string apps = "") =>
        "{\"displayName\":\"" + name + "\",\"state\":\"enabled\",\"grantControls\":{\"builtInControls\":[\"mfa\"]},"
        + "\"conditions\":{\"users\":{\"includeUsers\":[\"All\"]" + users + "},\"applications\":{\"includeApplications\":[\"All\"]" + apps + "}}}";

    [Theory]
    [InlineData("", "", "Pass", "Required by: Require MFA, with no exclusions.")]
    [InlineData(",\"excludeUsers\":[\"u1\",\"u2\"]", "", "Pass", "MFA is not required for: Admin One (user), Admin Two (user). Make sure these are the emergency access accounts.")]
    [InlineData(",\"excludeUsers\":[\"u1\"],\"excludeGroups\":[\"g1\"]", "", "Issue", "MFA is not required for: Contractors (group), Admin One (user). Exclude only")]
    [InlineData(",\"excludeRoles\":[\"62e90394-69f5-4237-9190-012177145e10\"],\"excludeGuestsOrExternalUsers\":{\"guestOrExternalUserTypes\":\"b2bCollaborationGuest\"}", "", "Issue", "guests or external users, Global Administrator (role)")]
    [InlineData("", ",\"excludeApplications\":[\"app-1\"]", "Issue", "MFA is not required for: Legacy portal (app)")]
    [InlineData(",\"excludeGroups\":[\"g-unreadable\"]", "", "Issue", "MFA is not required for: g-unreadable (group)")]
    public async Task MFA_policy_exclusions_are_listed(string users, string apps, string result, string details)
    {
        var tenant = new Tenant();
        tenant.Answers["conditionalAccess/policies"] = V(MfaPolicy("Require MFA", users, apps));
        tenant.Answers["groups/g1?"] = """{"displayName":"Contractors"}""";
        tenant.Answers["roleDefinitions/62e90394"] = """{"displayName":"Global Administrator"}""";
        tenant.Answers["servicePrincipals(appId='app-1')"] = """{"displayName":"Legacy portal"}""";
        tenant.Graph.On(r => r.Url.Contains("groups/g-unreadable", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Denied"));

        var mfa = (await tenant.RunAsync(areas: new[] { "Identity" }))["MFA required for all users"];

        Assert.Equal(result, mfa.Result);
        Assert.Contains(details, mfa.Details, StringComparison.Ordinal);
    }

    private static string StrengthPolicy(string users, string strength) =>
        "{\"displayName\":\"Strong admins\",\"state\":\"enabled\",\"conditions\":{\"users\":{" + users + "},\"applications\":{\"includeApplications\":[\"All\"]}},"
        + "\"grantControls\":{\"authenticationStrength\":" + strength + "}}";

    [Theory]
    [InlineData("\"includeUsers\":[\"All\"]", "{\"id\":\"custom\",\"allowedCombinations\":[\"fido2\",\"windowsHelloForBusiness\"]}", "Pass", "with no exclusions")]
    [InlineData("\"includeRoles\":[\"62e90394-69f5-4237-9190-012177145e10\"]", "{\"id\":\"00000000-0000-0000-0000-000000000004\"}", "Issue", "not required for these privileged roles: Privileged Role Administrator")]
    [InlineData("\"includeUsers\":[\"All\"],\"excludeRoles\":[\"62e90394-69f5-4237-9190-012177145e10\"]", "{\"id\":\"00000000-0000-0000-0000-000000000004\"}", "Issue", "privileged roles: Global Administrator")]
    [InlineData("\"includeUsers\":[\"All\"]", "{\"id\":\"00000000-0000-0000-0000-000000000002\",\"allowedCombinations\":[\"password,microsoftAuthenticatorPush\",\"fido2\"]}", "Issue", "No enabled Conditional Access policy requires phishing-resistant MFA")]
    public async Task Phishing_resistant_MFA_must_cover_every_privileged_role(string users, string strength, string result, string details)
    {
        var tenant = new Tenant();
        tenant.Answers["conditionalAccess/policies"] = V(StrengthPolicy(users, strength));

        var check = (await tenant.RunAsync(areas: new[] { "Identity" }))["Phishing-resistant MFA for admins"];

        Assert.Equal(result, check.Result);
        Assert.Contains(details, check.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_risk_or_device_code_policies_the_checks_are_issues()
    {
        var tenant = new Tenant();
        tenant.Answers["conditionalAccess/policies"] = V(MfaPolicy("Require MFA", ""));

        var results = await tenant.RunAsync(areas: new[] { "Identity" });

        Assert.Equal("Issue", results["Device code sign-in blocked"].Result);
        Assert.Equal("Issue", results["User risk policy"].Result);
        Assert.Contains("risk detections change nothing", results["Sign-in risk policy"].Details, StringComparison.Ordinal);
        Assert.Equal("Pass", results["Admin roles given to groups"].Result);
    }

    [Fact]
    public async Task Someone_excluded_from_one_policy_but_covered_by_another_is_not_a_gap()
    {
        var tenant = new Tenant();
        tenant.Answers["conditionalAccess/policies"] = V(
            MfaPolicy("MFA for staff", ",\"excludeGroups\":[\"g1\"]"),
            MfaPolicy("MFA for contractors", ",\"excludeGroups\":[\"g2\"]"),
            """{"displayName":"Block legacy","state":"enabled","conditions":{"users":{"includeUsers":["All"],"excludeGroups":["g1"]},"applications":{"includeApplications":["All"]},"clientAppTypes":["exchangeActiveSync","other"]},"grantControls":{"builtInControls":["block"]}}""");
        tenant.Answers["groups/g1?"] = """{"displayName":"Contractors"}""";

        var results = await tenant.RunAsync(areas: new[] { "Identity" });

        Assert.Equal("Pass", results["MFA required for all users"].Result);
        Assert.Contains("nobody is excluded from all of them", results["MFA required for all users"].Details, StringComparison.Ordinal);
        Assert.Equal("Issue", results["Legacy authentication blocked"].Result);
        Assert.Contains("Legacy authentication is not blocked for: Contractors (group)", results["Legacy authentication blocked"].Details, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "Pass", "cannot consent")]
    [InlineData("\"ManagePermissionGrantsForOwnedResource.microsoft-dynamically-managed-permissions-for-team\"", "Pass", "cannot consent")]
    [InlineData("\"ManagePermissionGrantsForSelf.microsoft-user-default-low\"", "Pass", "only to low-risk permissions")]
    [InlineData("\"ManagePermissionGrantsForSelf.microsoft-user-default-recommended\"", "Pass", "as Microsoft recommends")]
    [InlineData("\"ManagePermissionGrantsForSelf.contoso-sales-apps\"", "Issue", "custom consent policy (contoso-sales-apps)")]
    [InlineData("\"ManagePermissionGrantsForSelf.microsoft-user-default-low\",\"ManagePermissionGrantsForSelf.contoso-sales-apps\"", "Issue", "custom consent policy")]
    [InlineData("\"ManagePermissionGrantsForSelf.microsoft-user-default-legacy\"", "Issue", "any app asking for any permission")]
    public async Task User_consent_is_reported_for_every_kind_of_policy(string policies, string result, string details)
    {
        var tenant = new Tenant();
        tenant.Answers["policies/authorizationPolicy"] = $$$"""{"allowInvitesFrom":"adminsAndGuestInviters","defaultUserRolePermissions":{"permissionGrantPoliciesAssigned":[{{{policies}}}]}}""";

        var consent = (await tenant.RunAsync(areas: new[] { "Applications and consent" }))["User consent to apps"];

        Assert.Equal(result, consent.Result);
        Assert.Contains(details, consent.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Too_few_Global_Administrators_is_an_issue()
    {
        var tenant = new Tenant();
        tenant.Answers["roleManagement/directory/roleAssignments?"] = V("""{"principalId":"u1","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10"}""");

        var admins = (await tenant.RunAsync())["Global Administrators"];

        Assert.Equal("Issue", admins.Result);
        Assert.StartsWith("Only 1", admins.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sharing_and_invitation_levels_are_described()
    {
        foreach (var (level, invites, consent, expected) in new[]
        {
            ("disabled", "none", "", "people in the organization"),
            ("existingExternalUserSharingOnly", "adminsGuestInvitersAndAllMembers", "", "existing guests"),
        })
        {
            var tenant = new Tenant();
            tenant.Answers["admin/sharepoint/settings"] = $$$"""{"sharingCapability":"{{{level}}}"}""";
            tenant.Answers["policies/authorizationPolicy"] = $$$"""{"allowInvitesFrom":"{{{invites}}}","defaultUserRolePermissions":{"permissionGrantPoliciesAssigned":[{{{consent}}}]}}""";

            var results = await tenant.RunAsync();

            Assert.Contains(expected, results["Tenant sharing level"].Details, StringComparison.Ordinal);
            Assert.Equal("Pass", results["Guest invitations"].Result);
            Assert.Contains("cannot consent", results["User consent to apps"].Details, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Only_the_chosen_areas_are_checked()
    {
        var tenant = new Tenant();
        var areas = new[] { "Licensing and service", "Email DNS records" };

        var results = await tenant.RunAsync(areas: areas);

        Assert.Equal(new HealthCheckService((_, _) => Task.FromResult(""), new HttpClient(), tenant.Dns).CheckCount(areas), results.Count);
        Assert.All(results.Values, r => Assert.Contains(r.Area, areas));
        Assert.Contains("Unassigned licences", results.Keys);
        Assert.Contains("SPF records", results.Keys);
        // Only the domains (for DNS) and the licensing and service data are read: no users, devices or Defender data.
        Assert.DoesNotContain(tenant.Graph.Requests, r => r.Url.Contains("/users", StringComparison.Ordinal)
            || r.Url.Contains("managedDevices", StringComparison.Ordinal) || r.Url.Contains("securitycenter", StringComparison.Ordinal));
    }

    [Fact]
    public void The_Windows_DNS_lookup_returns_nothing_for_a_name_without_records()
    {
        // localhost is answered by Windows itself, so this needs no network.
        var dns = new WindowsDnsLookup();

        Assert.Empty(dns.Txt("localhost"));
        Assert.Null(dns.Cname("localhost"));
    }

    [Fact]
    public async Task Progress_counts_every_check_and_only_GET_requests_go_to_the_allowed_hosts()
    {
        var tenant = new Tenant();
        var progress = new Collect<int>();

        var results = await tenant.RunAsync(progress);

        Assert.Equal(results.Count, progress.Items.Max());
        Assert.Equal(new HealthCheckService((_, _) => Task.FromResult(""), new HttpClient(), tenant.Dns).CheckCount(), results.Count);
        Assert.Equal(HealthCheckService.Areas, results.Values.Select(r => r.Area).Distinct());
        Assert.All(tenant.Graph.Requests, r =>
        {
            Assert.Equal(HttpMethod.Get, r.Method);
            Assert.Contains(new Uri(r.RawUrl).Host, new[] { "graph.microsoft.com", "api.securitycenter.microsoft.com" });
        });
        Assert.Contains(tenant.Graph.Requests, r => r.Authorization == "Bearer token:https://api.securitycenter.microsoft.com");
    }
}
