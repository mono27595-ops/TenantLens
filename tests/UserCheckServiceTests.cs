using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TenantLens.Services;
using TenantLens.Tests.Fakes;
using Xunit;

namespace TenantLens.Tests;

public class UserCheckServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private const string Empty = """{"value":[]}""";
    private const string Jane = "jane@contoso.com";

    private static string V(params string[] items) => $$$"""{"value":[{{{string.Join(",", items)}}}]}""";

    /// <summary>A user with one healthy Windows laptop. Tests change single answers.</summary>
    private sealed class Tenant
    {
        public Dictionary<string, string> Answers { get; } = new()
        {
            ["users/jane@contoso.com?"] = """{"id":"u1","displayName":"Jane Doe","userPrincipalName":"jane@contoso.com","mail":"jane@contoso.com","accountEnabled":true,"licenseAssignmentStates":[{"skuId":"e3","state":"Active"}],"onPremisesProvisioningErrors":[]}""",
            ["userRegistrationDetails/u1"] = """{"isMfaRegistered":true,"methodsRegistered":["microsoftAuthenticatorPush","mobilePhone"]}""",
            ["riskyUsers/u1"] = """{"riskState":"none","riskLevel":"none"}""",
            ["auditLogs/signIns"] = V(
                """{"status":{"errorCode":0},"conditionalAccessStatus":"success","riskLevelDuringSignIn":"none","deviceDetail":{"deviceId":"d1"}}""",
                """{"status":{"errorCode":50140,"failureReason":"Keep me signed in interrupt"},"deviceDetail":{"deviceId":"d1"}}"""),
            ["auditLogs/directoryAudits"] = V("""{"activityDisplayName":"Update user","result":"success"}"""),
            ["users/u1/managedDevices"] = V("""{"id":"m1","deviceName":"LAPTOP-1","operatingSystem":"Windows","complianceState":"compliant","lastSyncDateTime":"2026-12-11T00:00:00Z","isEncrypted":true,"azureADDeviceId":"d1"}"""),
            ["m1/deviceConfigurationStates"] = V("""{"displayName":"Wi-Fi","state":"compliant"}"""),
            ["users/u1/mobileAppIntentAndStates"] = V("""{"managedDeviceIdentifier":"m1","mobileAppList":[{"displayName":"Teams","installState":"installed"}]}"""),
            ["m1/windowsProtectionState"] = """{"realTimeProtectionEnabled":true,"signatureUpdateOverdue":false,"detectedMalwareState":[{"displayName":"Old","state":"cleaned"}]}""",
            ["senderAddress eq 'jane@contoso.com'"] = V("""{"recipientAddress":"bob@fabrikam.com","subject":"Hello","status":"Delivered"}"""),
            ["recipientAddress eq 'jane@contoso.com'"] = V("""{"senderAddress":"bob@fabrikam.com","subject":"Re: Hello","status":"delivered"}"""),
            ["security/incidents"] = V("""{"displayName":"Other user","severity":"high","alerts":[{"serviceSource":"microsoftDefenderForOffice365","evidence":[{"userAccount":{"azureAdUserId":"u9"}}]}]}"""),
            ["ediscoveryCases/c1/legalHolds/h1/userSources"] = V("""{"email":"someone.else@contoso.com"}"""),
            ["ediscoveryCases/c1/legalHolds"] = V("""{"id":"h1","displayName":"Hold","isEnabled":true}"""),
            ["security/cases/ediscoveryCases"] = V("""{"id":"c1","displayName":"Case","status":"active"}""", """{"id":"c2","displayName":"Old","status":"closed"}"""),
            ["api/machines/mde1/alerts"] = V("""{"title":"Old alert","severity":"Low","status":"Resolved"}"""),
            ["api/machines/mde1/vulnerabilities"] = V("""{"id":"CVE-1","severity":"Critical","publicExploit":false}""", """{"id":"CVE-2","severity":"High","publicExploit":true}"""),
            ["api/machineactions"] = V(
                """{"type":"Unisolate","status":"Succeeded","creationDateTimeUtc":"2026-12-10T00:00:00Z"}""",
                """{"type":"Isolate","status":"Succeeded","creationDateTimeUtc":"2026-12-01T00:00:00Z"}""",
                """{"type":"RestrictCodeExecution","status":"Failed","creationDateTimeUtc":"2026-12-02T00:00:00Z"}"""),
            ["api/machines"] = V("""{"id":"mde1","aadDeviceId":"d1","healthStatus":"Active","riskScore":"Low","exposureLevel":"Low","lastSeen":"2026-12-12T00:00:00Z"}"""),
            ["users/u1/drive"] = """{"quota":{"total":1099511627776,"used":5368709120}}""",
        };

        public FakeGraph Graph { get; } = new();

        public IReadOnlyCollection<string>? UsedProducts { get; init; }

        public async Task<UserCheckResult> CheckAsync(string user = Jane, IProgress<(int Done, int Total)>? progress = null)
        {
            foreach (var (part, json) in Answers)
            {
                Graph.Get(part, json);
            }
            Graph.Get("https://", Empty);
            var service = new UserCheckService((resource, _) => Task.FromResult("token:" + resource), Graph.Client()) { UsedProducts = UsedProducts };
            return await service.CheckAsync(user, Now, progress, CancellationToken.None);
        }
    }

    private static Dictionary<string, Models.HealthCheckItem> ByName(UserCheckResult result) =>
        result.Items.ToDictionary(i => $"{i.Area}|{i.Check}");

    [Fact]
    public async Task A_healthy_user_and_device_pass()
    {
        var tenant = new Tenant();
        var progress = new Collect<(int Done, int Total)>();

        var result = await tenant.CheckAsync(progress: progress);

        Assert.Equal("Jane Doe", result.UserName);
        Assert.All(result.Items, i => Assert.True(i.Result == "Pass", $"{i.Area} / {i.Check}: {i.Result}: {i.Details}"));
        Assert.Equal(18, result.Items.Count(i => i.Area == "Account"));
        Assert.Equal("OneDrive uses 5 GB of 1 TB (0%), under 90% of its limit.", ByName(result)["Account|OneDrive storage"].Details);
        Assert.Equal(9, result.Items.Count(i => i.Area == "LAPTOP-1"));
        Assert.Equal((result.Items.Count, result.Items.Count), progress.Items.Last());
        Assert.All(progress.Items, p => Assert.Equal(result.Items.Count, p.Total));
        Assert.Contains(tenant.Graph.Requests, r => r.Url.Contains("receivedDateTime ge 2026-12-05T12:00:00Z and receivedDateTime le 2026-12-12T12:00:00Z and senderAddress eq 'jane@contoso.com'", StringComparison.Ordinal));
        Assert.All(tenant.Graph.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Contains(tenant.Graph.Requests, r => r.Url.Contains("userId eq 'u1' and createdDateTime ge 2026-12-05T12:00:00Z", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Problems_of_the_user_and_the_device_are_issues()
    {
        var tenant = new Tenant();
        var a = tenant.Answers;
        a["users/jane@contoso.com?"] = """{"id":"u1","displayName":"Jane Doe","userPrincipalName":"jane@contoso.com","mail":"jane@contoso.com","accountEnabled":false,"licenseAssignmentStates":[{"skuId":"e5","state":"Error","error":"CountViolation","assignedByGroup":"g1"}],"onPremisesProvisioningErrors":[{"category":"PropertyConflict","propertyCausingError":"UserPrincipalName"}]}""";
        a["userRegistrationDetails/u1"] = """{"isMfaRegistered":true,"methodsRegistered":["mobilePhone"]}""";
        a["riskyUsers/u1"] = """{"riskState":"atRisk","riskLevel":"high","riskLastUpdatedDateTime":"2026-12-10T00:00:00Z"}""";
        a["auditLogs/signIns"] = V(
            """{"status":{"errorCode":50126,"failureReason":"Invalid username or password."},"deviceDetail":{"deviceId":"d1"},"conditionalAccessStatus":"notApplied"}""",
            """{"status":{"errorCode":50126,"failureReason":"Invalid username or password."},"deviceDetail":{"deviceId":"d1"}}""",
            """{"status":{"errorCode":53003,"failureReason":"Blocked by Conditional Access."},"conditionalAccessStatus":"failure","appliedConditionalAccessPolicies":[{"displayName":"Require compliant device","result":"failure"}],"deviceDetail":{"deviceId":"other"}}""",
            """{"status":{"errorCode":0},"createdDateTime":"2026-12-11T03:00:00Z","appDisplayName":"OfficeHome","riskLevelDuringSignIn":"high","ipAddress":"203.0.113.9","location":{"countryOrRegion":"XX","city":"Faraway"}}""",
            """{"status":{"errorCode":0},"createdDateTime":"2026-11-20T09:00:00Z","location":{"countryOrRegion":"PL","city":"Warsaw"}}""");
        a["auditLogs/directoryAudits"] = V(
            """{"activityDisplayName":"Reset password ","result":"failure","resultReason":"Password does not meet policy"}""",
            """{"activityDisplayName":"User registered security info","result":"success","activityDateTime":"2026-12-11T03:05:00Z","initiatedBy":{"user":{"userPrincipalName":"jane@contoso.com"}}}""");
        a["users/u1/transitiveMemberOf"] = V("""{"id":"g7","displayName":"Tier 0 admins"}""");
        a["roleManagement/directory/roleAssignments"] = V("""{"principalId":"g7","roleDefinitionId":"62e90394-69f5-4237-9190-012177145e10"}""");
        a["messageRules"] = V(
            """{"displayName":"x","isEnabled":true,"actions":{"forwardTo":[{"emailAddress":{"address":"drop@evil.example"}}],"moveToFolder":"AAMk","markAsRead":true}}""",
            """{"displayName":"To my team","isEnabled":true,"actions":{"forwardTo":[{"emailAddress":{"address":"bob@contoso.com"}}]}}""",
            """{"displayName":"Off","isEnabled":false,"actions":{"delete":true}}""");
        a["domains?"] = V("""{"id":"contoso.com"}""");
        a["oauth2PermissionGrants"] = V("""{"clientId":"c9","scope":"Mail.Read offline_access"}""");
        a["servicePrincipals/c9"] = """{"displayName":"PDF Helper"}""";
        a["users/u1/managedDevices"] = V("""{"id":"m1","deviceName":"LAPTOP-1","operatingSystem":"Windows","complianceState":"noncompliant","lastSyncDateTime":"2026-11-01T00:00:00Z","isEncrypted":false,"azureADDeviceId":"d1"}""");
        a["m1/deviceCompliancePolicyStates"] = V("""{"displayName":"Windows compliance","state":"nonCompliant","settingStates":[{"settingName":"BitLocker","state":"nonCompliant"},{"settingName":"Firewall","state":"compliant"}]}""");
        a["m1/deviceConfigurationStates"] = V("""{"displayName":"VPN","state":"error"}""");
        a["users/u1/mobileAppIntentAndStates"] = V("""{"managedDeviceIdentifier":"m1","mobileAppList":[{"displayName":"Company Portal","installState":"failed"}]}""");
        a["m1/windowsProtectionState"] = """{"realTimeProtectionEnabled":false,"signatureUpdateOverdue":true,"quickScanOverdue":true,"rebootRequired":true,"detectedMalwareState":[{"displayName":"Trojan:Win32/X","severity":"severe","state":"detected"}]}""";
        a["api/machines/mde1/alerts"] = V("""{"title":"Suspicious PowerShell","severity":"High","status":"New"}""");
        a["senderAddress eq 'jane@contoso.com'"] = V("""{"recipientAddress":"bob@fabrikam.com","subject":"Invoice","status":"Failed"}""");
        a["recipientAddress eq 'jane@contoso.com'"] = V("""{"senderAddress":"spam@bad.example","subject":"Win","status":"FilteredAsSpam"}""", """{"senderAddress":"x@y.example","subject":"Doc","status":"quarantined"}""");
        a["security/incidents"] = V("""{"displayName":"Phish delivered","severity":"medium","alerts":[{"serviceSource":"microsoftDefenderForOffice365","evidence":[{"recipientEmailAddress":"jane@contoso.com"}]}]}""");
        a["ediscoveryCases/c1/legalHolds/h1/userSources"] = V("""{"email":"jane@contoso.com"}""");
        a["api/machines/mde1/vulnerabilities"] = V("""{"id":"CVE-9","severity":"Critical","exploitVerified":true}""");
        a["api/machineactions"] = V(
            """{"type":"Isolate","status":"Succeeded","creationDateTimeUtc":"2026-12-11T00:00:00Z"}""",
            """{"type":"Unisolate","status":"Succeeded","creationDateTimeUtc":"2026-12-01T00:00:00Z"}""",
            """{"type":"RestrictCodeExecution","status":"Pending","creationDateTimeUtc":"2026-12-11T00:00:00Z"}""");
        a["api/machines"] = V("""{"id":"mde1","aadDeviceId":"d1","healthStatus":"ImpairedCommunication","riskScore":"High","exposureLevel":"High","lastSeen":"2026-11-01T00:00:00Z"}""");
        a["users/u1/drive"] = """{"quota":{"total":1099511627776,"used":989560464999}}""";

        var result = await tenant.CheckAsync();

        Assert.All(result.Items, i => Assert.True(i.Result == "Issue", $"{i.Area} / {i.Check}: {i.Result}: {i.Details}"));
        var items = ByName(result);
        Assert.Contains("2 failed sign-ins: 50126 Invalid username or password (2×)", items["LAPTOP-1|Failed sign-ins from this device (last 7 days)"].Details, StringComparison.Ordinal);
        Assert.Contains("Require compliant device", items["Account|Blocked by Conditional Access (last 7 days)"].Details, StringComparison.Ordinal);
        Assert.Contains("Windows compliance: BitLocker", items["LAPTOP-1|Compliance"].Details, StringComparison.Ordinal);
        Assert.DoesNotContain("Firewall", items["LAPTOP-1|Compliance"].Details, StringComparison.Ordinal);
        Assert.Contains("Trojan:Win32/X", items["LAPTOP-1|Defender antivirus"].Details, StringComparison.Ordinal);
        Assert.Contains("CountViolation, from a group", items["Account|Licence assignment"].Details, StringComparison.Ordinal);
        Assert.Contains("1 failed, 1 filtered as spam, 1 quarantined", items["Account|Failed or blocked mail (last 7 days)"].Details, StringComparison.Ordinal);
        Assert.Contains("Phish delivered (medium)", items["Account|Open security incidents involving the user"].Details, StringComparison.Ordinal);
        Assert.Contains("Case: Hold", items["Account|eDiscovery holds"].Details, StringComparison.Ordinal);
        var defender = items["LAPTOP-1|Defender for Endpoint"].Details;
        Assert.Contains("Isolated from the network since", defender, StringComparison.Ordinal);
        Assert.Contains("app execution restricted since", defender, StringComparison.Ordinal);
        Assert.Contains("high risk score", defender, StringComparison.Ordinal);
        Assert.Contains("CVE-9", items["LAPTOP-1|Critical vulnerabilities"].Details, StringComparison.Ordinal);
        Assert.StartsWith("Holds privileged roles: Global Administrator (through Tier 0 admins).", items["Account|Admin roles"].Details, StringComparison.Ordinal);
        Assert.StartsWith("1 change: User registered security info on ", items["Account|Password and sign-in method changes (last 30 days)"].Details, StringComparison.Ordinal);
        Assert.Contains("by jane@contoso.com", items["Account|Password and sign-in method changes (last 30 days)"].Details, StringComparison.Ordinal);
        var rules = items["Account|Suspicious inbox rules"].Details;
        Assert.Contains("x (forwards to drop@evil.example outside the organization; moves mail and marks it as read)", rules, StringComparison.Ordinal);
        Assert.Contains("Forwarding inside the organization: To my team.", rules, StringComparison.Ordinal);
        Assert.DoesNotContain("Off", rules, StringComparison.Ordinal);
        Assert.Contains("PDF Helper (Mail.Read; unverified publisher)", items["Account|Apps the user consented to"].Details, StringComparison.Ordinal);
        Assert.Contains("XX, Faraway on ", items["Account|Sign-ins from new countries (last 7 days)"].Details, StringComparison.Ordinal);
        Assert.Contains("(OfficeHome, 203.0.113.9)", items["Account|Sign-ins from new countries (last 7 days)"].Details, StringComparison.Ordinal);
        Assert.StartsWith("OneDrive uses 922 GB of 1 TB (90%).", items["Account|OneDrive storage"].Details, StringComparison.Ordinal);
        Assert.Contains(tenant.Graph.Requests, r => r.Url.Contains("createdDateTime ge 2026-11-12T12:00:00Z and status/errorCode eq 0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_user_without_OneDrive_is_not_applicable_and_a_refusal_is_not_a_pass()
    {
        var withoutOneDrive = new Tenant();
        withoutOneDrive.Graph.Get("users/u1/drive", """{"error":{"code":"itemNotFound","message":"Not found"}}""", HttpStatusCode.NotFound);
        var refused = new Tenant();
        refused.Graph.Get("users/u1/drive", """{"error":{"code":"accessDenied","message":"Access denied"}}""", HttpStatusCode.Forbidden);

        var missing = ByName(await withoutOneDrive.CheckAsync())["Account|OneDrive storage"];
        var denied = ByName(await refused.CheckAsync())["Account|OneDrive storage"];

        Assert.Equal("n/a", missing.Result);
        Assert.StartsWith("The user has no OneDrive.", missing.Details, StringComparison.Ordinal);
        Assert.Equal("n/a", denied.Result);
        Assert.Contains("Sites.Read.All", denied.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_can_be_found_by_email_address()
    {
        var tenant = new Tenant();
        tenant.Answers.Remove("users/jane@contoso.com?");
        tenant.Answers["users/jane.doe@contoso.com?"] = """{"error":{"code":"Request_ResourceNotFound","message":"Not found"}}""";
        tenant.Graph.On(r => r.Url.Contains("users/jane.doe@contoso.com?", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "Not found"));
        tenant.Answers["users?$filter=mail eq 'jane.doe@contoso.com'"] = V("""{"id":"u1","displayName":"Jane Doe","accountEnabled":true}""");

        var result = await tenant.CheckAsync("jane.doe@contoso.com");

        Assert.Equal("Jane Doe", result.UserName);
        Assert.Contains(tenant.Graph.Requests, r => r.Url.Contains("proxyAddresses/any(p:p eq 'smtp:jane.doe@contoso.com')", StringComparison.Ordinal) && r.ConsistencyLevel == "eventual");
    }

    [Fact]
    public async Task An_unknown_user_gives_no_results_and_a_shared_address_asks_for_the_UPN()
    {
        var tenant = new Tenant();
        tenant.Graph.On(r => r.Url.Contains("users/nobody@contoso.com?", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "Not found"));
        tenant.Graph.On(r => r.Url.Contains("users/shared@contoso.com?", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "Not found"));
        tenant.Answers["users?$filter=mail eq 'shared@contoso.com'"] = V("""{"id":"a"}""", """{"id":"b"}""");

        var unknown = await tenant.CheckAsync("nobody@contoso.com");

        Assert.Null(unknown.UserName);
        Assert.Empty(unknown.Items);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => tenant.CheckAsync("shared@contoso.com"));
        Assert.Contains("2 users", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_devices_or_permissions_the_checks_are_not_applicable()
    {
        var tenant = new Tenant();
        tenant.Answers["users/u1/managedDevices"] = Empty;
        tenant.Graph.On(r => r.Url.Contains("auditLogs/signIns", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Tenant does not have a SKU"));
        tenant.Graph.On(r => r.Url.Contains("riskyUsers/u1", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "Not found"));

        var items = ByName(await tenant.CheckAsync());

        Assert.Equal("n/a", items["Devices|Intune devices"].Result);
        Assert.Contains("no devices", items["Devices|Intune devices"].Details, StringComparison.Ordinal);
        Assert.Equal("n/a", items["Account|Failed sign-ins (last 7 days)"].Result);
        Assert.StartsWith("Not licensed", items["Account|Failed sign-ins (last 7 days)"].Details, StringComparison.Ordinal);
        // A user who was never risky is not in the risky users list.
        Assert.Equal("Pass", items["Account|User risk"].Result);
    }

    [Theory]
    [InlineData("Insufficient privileges to complete the operation.", "Missing permission")]
    [InlineData("Tenant is not licensed for Identity Protection (AadPremiumP2)", "Not licensed")]
    public async Task User_risk_that_cannot_be_read_is_not_applicable_and_never_a_pass(string error, string expected)
    {
        var tenant = new Tenant();
        tenant.Graph.On(r => r.Url.Contains("riskyUsers/u1", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, error));

        var risk = ByName(await tenant.CheckAsync())["Account|User risk"];

        Assert.Equal("n/a", risk.Result);
        Assert.StartsWith(expected, risk.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Devices_that_cannot_be_read_and_devices_not_in_Defender_are_reported()
    {
        var unreadable = new Tenant();
        unreadable.Graph.On(r => r.Url.Contains("users/u1/managedDevices", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden, "Denied"));
        Assert.Contains("DeviceManagementManagedDevices.Read.All", ByName(await unreadable.CheckAsync())["Devices|Intune devices"].Details, StringComparison.Ordinal);

        var notOnboarded = new Tenant();
        notOnboarded.Answers["api/machines"] = Empty;
        var results = ByName(await notOnboarded.CheckAsync());
        Assert.Equal("Issue", results["LAPTOP-1|Defender for Endpoint"].Result);
        Assert.Contains("not onboarded", results["LAPTOP-1|Defender for Endpoint"].Details, StringComparison.Ordinal);
        Assert.Equal("n/a", results["LAPTOP-1|Defender alerts"].Result);
        Assert.Equal("n/a", results["LAPTOP-1|Critical vulnerabilities"].Result);
    }

    [Fact]
    public async Task Throttling_a_missing_service_principal_and_wrapped_Intune_errors_are_explained()
    {
        var tenant = new Tenant();
        // Intune keeps answering 429; Retry-After 0 keeps the test fast.
        tenant.Graph.On(r => r.Url.Contains("m1/deviceConfigurationStates", StringComparison.Ordinal), _ =>
        {
            var busy = FakeGraph.Error(HttpStatusCode.TooManyRequests, "Too many requests");
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
            return busy;
        });
        tenant.Graph.On(r => r.Url.Contains("messageTraces", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.Forbidden,
            "Service principal-less Authentication failed: the service principal for App ID 8bd644d1-64a1-4d4b-ae52-2e0cbf64e373 was not found."));
        // Intune puts its own JSON error inside the message.
        tenant.Graph.On(r => r.Url.Contains("m1/deviceCompliancePolicyStates", StringComparison.Ordinal), _ => FakeGraph.Json(
            """{"error":{"code":"BadRequest","message":"{\r\n  \"_version\": 3,\r\n  \"Message\": \"An error has occurred - Operation ID (for customer support): 0000 - Activity ID: abcd\"\r\n}"}}""",
            HttpStatusCode.BadRequest));
        tenant.Answers["users/u1/managedDevices"] = V("""{"id":"m1","deviceName":"LAPTOP-1","operatingSystem":"Windows","complianceState":"noncompliant","lastSyncDateTime":"2026-12-11T00:00:00Z","isEncrypted":true,"azureADDeviceId":"d1"}""");

        var items = ByName(await tenant.CheckAsync());

        var profiles = items["LAPTOP-1|Configuration profiles"];
        Assert.Equal("n/a", profiles.Result);
        Assert.Contains("slow down", profiles.Details, StringComparison.Ordinal);
        Assert.Equal(6, tenant.Graph.Requests.Count(r => r.Url.Contains("m1/deviceConfigurationStates", StringComparison.Ordinal)));
        Assert.StartsWith("Not set up in this tenant", items["Account|Failed or blocked mail (last 7 days)"].Details, StringComparison.Ordinal);
        var compliance = items["LAPTOP-1|Compliance"].Details;
        Assert.Contains("400 An error has occurred", compliance, StringComparison.Ordinal);
        Assert.DoesNotContain("Operation ID", compliance, StringComparison.Ordinal);
        Assert.DoesNotContain("_version", compliance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Checks_for_products_the_tenant_does_not_use_are_skipped()
    {
        var entraOnly = new Tenant { UsedProducts = new List<string>() };

        var result = await entraOnly.CheckAsync();

        Assert.Equal(new[] { "Account" }, result.Items.Select(i => i.Area).Distinct());
        Assert.Equal(new[]
        {
            "Sign-in allowed", "Licence assignment", "Failed directory changes (last 30 days)", "Admin roles",
            "Password and sign-in method changes (last 30 days)", "Apps the user consented to"
        }, result.Items.Select(i => i.Check));
        Assert.DoesNotContain(entraOnly.Graph.Requests, r => r.Url.Contains("managedDevices", StringComparison.Ordinal)
            || r.Url.Contains("signIns", StringComparison.Ordinal) || r.Url.Contains("messageTraces", StringComparison.Ordinal)
            || r.Url.Contains("messageRules", StringComparison.Ordinal) || r.Url.Contains("roleEligibilitySchedules", StringComparison.Ordinal));

        var intuneOnly = new Tenant { UsedProducts = new List<string> { Products.Intune } };
        var devices = (await intuneOnly.CheckAsync()).Items.Where(i => i.Area == "LAPTOP-1").Select(i => i.Check).ToList();
        Assert.Contains("Defender antivirus", devices);
        Assert.DoesNotContain("Defender for Endpoint", devices);
        Assert.DoesNotContain("Defender alerts", devices);
        Assert.DoesNotContain(devices, d => d.StartsWith("Failed sign-ins", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Edge_cases_of_the_access_checks()
    {
        var tenant = new Tenant();
        tenant.Graph.On(r => r.Url.Contains("messageRules", StringComparison.Ordinal), _ => FakeGraph.Error(HttpStatusCode.NotFound, "MailboxNotEnabledForRESTAPI"));
        tenant.Answers["auditLogs/signIns"] = V("""{"status":{"errorCode":0},"createdDateTime":"2026-12-11T03:00:00Z","location":{"countryOrRegion":"PL"}}""");
        tenant.Answers["roleEligibilitySchedules"] = V("""{"principalId":"u1","roleDefinitionId":"fe930be7-5e62-47db-91af-98c3a49a38b1"}""");
        tenant.Answers["roleManagement/directory/roleAssignments"] = V("""{"principalId":"u1","roleDefinitionId":"custom-1"}""");
        tenant.Answers["roleDefinitions"] = V("""{"id":"custom-1","displayName":"Report Reader Plus"}""");
        tenant.Answers["oauth2PermissionGrants"] = V("""{"clientId":"c1","scope":"User.Read openid"}""");
        tenant.Answers["servicePrincipals/c1"] = """{"displayName":"Zoom","verifiedPublisher":{"verifiedPublisherId":"123"}}""";

        var items = ByName(await tenant.CheckAsync());

        Assert.Equal("n/a", items["Account|Suspicious inbox rules"].Result);
        Assert.Contains("no Exchange Online mailbox", items["Account|Suspicious inbox rules"].Details, StringComparison.Ordinal);
        Assert.Contains("no earlier sign-in history", items["Account|Sign-ins from new countries (last 7 days)"].Details, StringComparison.Ordinal);
        var roles = items["Account|Admin roles"];
        Assert.Equal("Issue", roles.Result);
        Assert.Contains("User Administrator (eligible in PIM)", roles.Details, StringComparison.Ordinal);
        Assert.Equal("1 app, none with access to mail, files or chats: Zoom.", items["Account|Apps the user consented to"].Details);
    }

    [Fact]
    public async Task Only_Windows_devices_get_Defender_checks_and_unregistered_MFA_is_an_issue()
    {
        var tenant = new Tenant();
        tenant.Answers["users/u1/managedDevices"] = V("""{"id":"m2","deviceName":"IPHONE","operatingSystem":"iOS","complianceState":"compliant","lastSyncDateTime":"2026-12-11T00:00:00Z","isEncrypted":false}""");
        tenant.Answers["userRegistrationDetails/u1"] = """{"isMfaRegistered":false,"methodsRegistered":[]}""";

        var result = await tenant.CheckAsync();

        Assert.DoesNotContain(result.Items, i => i.Area == "IPHONE" && i.Check.StartsWith("Defender", StringComparison.Ordinal));
        Assert.Equal("Pass", ByName(result)["IPHONE|Check-in and encryption"].Result);
        Assert.Equal("Issue", ByName(result)["Account|MFA registration"].Result);
    }
}
