using System.Net;
using System.Text;
using Azure.Core;
using HexaControl.Connectors;
using HexaControl.Connectors.Graph;
using Microsoft.Extensions.Options;

namespace HexaControl.Core.Tests;

public class GraphPostureSourceTests
{
    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext c, CancellationToken ct) => new("t", DateTimeOffset.UtcNow.AddHours(1));
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext c, CancellationToken ct) => new(GetToken(c, ct));
    }

    private sealed class FakeGraph(Func<string, (HttpStatusCode, string)> route) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls.Add($"{r.Method} {r.RequestUri!.PathAndQuery}");
            var (code, body) = route(r.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static (GraphPostureSource, FakeGraph) Build(Func<string, (HttpStatusCode, string)> route, TokenCredential? cred = null)
    {
        var fake = new FakeGraph(route);
        var http = new HttpClient(new ReadOnlyGuardHandler { InnerHandler = fake }) { BaseAddress = new Uri("https://graph.microsoft.com") };
        var src = new GraphPostureSource(new GraphReader(http, cred ?? new FakeCredential()), new ArmReader(http, cred ?? new FakeCredential()),
            Options.Create(new GraphOptions { CacheSeconds = 0 }), TimeProvider.System);
        return (src, fake);
    }

    private static (HttpStatusCode, string) Ok(string json) => (HttpStatusCode.OK, json);

    private static (HttpStatusCode, string) Route(string path) => path switch
    {
        "/v1.0/reports/authenticationMethods/userRegistrationDetails" => Ok("""
            {"value":[{"isMfaRegistered":true,"isAdmin":true},{"isMfaRegistered":false,"isAdmin":true},{"isMfaRegistered":true,"isAdmin":false},{"isMfaRegistered":true,"isAdmin":false}]}
            """),
        "/v1.0/identity/conditionalAccess/policies" => Ok("""{"value":[{"state":"enabled"},{"state":"disabled"}]}"""),
        "/v1.0/roleManagement/directory/roleAssignments" => Ok("""{"value":[{"id":"1"},{"id":"2"},{"id":"3"}]}"""),
        "/v1.0/users" => Ok("""
            {"value":[{"createdDateTime":"2020-01-01T00:00:00Z","signInActivity":{"lastSignInDateTime":"2020-02-01T00:00:00Z"}},
                      {"createdDateTime":"2020-01-01T00:00:00Z","signInActivity":{"lastSignInDateTime":"2999-01-01T00:00:00Z"}}]}
            """),
        "/v1.0/deviceManagement/managedDevices" => Ok("""
            {"value":[{"complianceState":"compliant","isEncrypted":true,"lastSyncDateTime":"2999-01-01T00:00:00Z"},
                      {"complianceState":"noncompliant","isEncrypted":false,"lastSyncDateTime":"2020-01-01T00:00:00Z"}]}
            """),
        "/v1.0/security/incidents" => Ok("""{"value":[{"status":"active","severity":"high"},{"status":"resolved","severity":"high"},{"status":"active","severity":"low"}]}"""),
        "/v1.0/security/secureScores" => Ok("""{"value":[{"currentScore":30,"maxScore":60}]}"""),
        "/v1.0/security/runHuntingQuery" => Ok("""{"results":[{"Total":10,"Onboarded":9,"Events":40,"Devices":3}]}"""),
        "/subscriptions" => Ok("""{"value":[{"subscriptionId":"s1","state":"Enabled"},{"subscriptionId":"s2","state":"Disabled"}]}"""),
        "/subscriptions/s1/providers/Microsoft.Security/pricings" => Ok("""{"value":[{"properties":{"pricingTier":"Standard"}}]}"""),
        "/providers/Microsoft.ResourceGraph/resources" => Ok("""{"data":[{"Healthy":8,"Unhealthy":2,"Count":5}]}"""),
        "/beta/security/dataSecurityAndGovernance/sensitivityLabels" => Ok("""{"value":[{"name":"Public","isActive":true},{"name":"Confidential","isActive":true},{"name":"Old","isActive":false,"parent":{"id":"x"}}]}"""),
        "/v1.0/security/labels/retentionLabels" => Ok("""{"value":[{"displayName":"Records","isInUse":true,"behaviorDuringRetentionPeriod":"retainAsRecord","actionAfterRetentionPeriod":"delete"}]}"""),
        "/beta/security/auditLog/queries" => Ok("""{"id":"q1","status":"notStarted"}"""),
        "/beta/security/auditLog/queries/q1" => Ok("""{"id":"q1","status":"succeeded"}"""),
        "/beta/security/auditLog/queries/q1/records" => Ok("""{"value":[{"operation":"AnonymousLinkCreated","userPrincipalName":"secret@x.com"},{"operation":"AnonymousLinkCreated"},{"operation":"SharingSet"}]}"""),
        "/v1.0/security/alerts_v2" => Ok("""{"value":[{"status":"new","severity":"high","incidentId":"7","category":"Exfiltration"},{"status":"resolved","severity":"high"}]}"""),
        "/v1.0/security/cases/ediscoveryCases" => Ok("""{"value":[{"status":"active","createdDateTime":"2020-01-01T00:00:00Z"},{"status":"closed"}]}"""),
        "/v1.0/organization" => Ok("""{"value":[{"displayName":"Contoso"}]}"""),
        _ => (HttpStatusCode.NotFound, "{}"),
    };

    [Fact]
    public async Task Aggregates_entra_intune_and_defender_to_counts()
    {
        var (src, fake) = Build(Route);
        var snap = await src.GetSnapshotAsync(default);

        Assert.Equal("Contoso", snap.TenantName);
        var entra = snap.Workloads.Single(w => w.Workload == "entra");
        Assert.Equal(75, entra.Score);                       // 3 of 4 users MFA registered
        Assert.Contains(entra.Facts, f => f.Contains("1 of 2 privileged accounts without MFA"));
        Assert.Contains(entra.Facts, f => f.Contains("1 of 2 Conditional Access policies enabled"));
        Assert.Contains(entra.Facts, f => f.StartsWith("3 directory role assignments"));
        Assert.Contains(entra.Facts, f => f.Contains("1 of 2 guest accounts inactive"));
        Assert.Contains(entra.Priorities, p => p.Severity == "Critical");

        var intune = snap.Workloads.Single(w => w.Workload == "intune");
        Assert.Equal(50, intune.Score);
        Assert.Contains(intune.Facts, f => f.Contains("2 devices enrolled; 1 currently non-compliant"));
        Assert.Contains(intune.Facts, f => f.Contains("1 devices not synced"));

        var def = snap.Workloads.Single(w => w.Workload == "defender");
        Assert.Equal(50, def.Score);                         // Secure Score 30/60
        Assert.Contains(def.Facts, f => f.StartsWith("2 open XDR incidents; 1 high severity"));

        Assert.Contains(def.Facts, f => f.StartsWith("90% endpoint onboarding coverage (9 of 10"));
        Assert.Contains(def.Facts, f => f.StartsWith("40 ASR rule events on 3 devices"));

        var az = snap.Workloads.Single(w => w.Workload == "azure");
        Assert.Equal(80, az.Score);                          // 8 healthy of 10 assessments
        Assert.Contains(az.Facts, f => f.StartsWith("Defender for Cloud paid plans on 1 of 1 subscriptions"));
        Assert.Contains(az.Facts, f => f.StartsWith("2 unhealthy of 10"));

        Assert.All(snap.Health, h => Assert.Equal("Healthy", h.State));
        // Reads only: GET, plus POST solely to the reviewed read-only query endpoints.
        Assert.All(fake.Calls, c => Assert.True(c.StartsWith("GET ")
            || c.StartsWith("POST /v1.0/security/runHuntingQuery") || c.StartsWith("POST /providers/Microsoft.ResourceGraph/resources")
            || c.StartsWith("POST /beta/security/auditLog/queries"), c));
    }

    [Fact]
    public async Task Purview_collects_labels_audit_alerts_and_cases_as_counts_only()
    {
        var (src, _) = Build(Route);
        var snap = await src.GetSnapshotAsync(default);
        var pv = snap.Workloads.Single(w => w.Workload == "purview");

        Assert.Null(pv.Score);                                   // no approved scoring method: seed score is kept
        Assert.Contains(pv.Facts, f => f.StartsWith("2 sensitivity labels available (1 inactive)"));
        Assert.Contains(pv.Facts, f => f.StartsWith("1 retention labels; 1 in use"));
        Assert.Contains(pv.Facts, f => f.StartsWith("3 external sharing events in the last 7 days"));
        Assert.Contains(pv.Facts, f => f.Contains("1 open Purview DLP alerts; 1 high severity"));
        Assert.Contains(pv.Facts, f => f.StartsWith("1 active eDiscovery cases of 2"));
        Assert.Contains(snap.Readiness!.Rows, r => r.Capability == "Sensitivity labels" && r.Readiness == "Ready");
        // No identity from the audit records may reach the findings.
        Assert.DoesNotContain("secret@x.com", System.Text.Json.JsonSerializer.Serialize(pv));
    }

    [Fact]
    public async Task Purview_forbidden_everywhere_is_an_isolated_connector_error()
    {
        var (src, _) = Build(p => p.StartsWith("/beta/") || p.Contains("labels") || p.Contains("alerts_v2") || p.Contains("ediscovery") ? (HttpStatusCode.Forbidden, "{}") : Route(p));
        var snap = await src.GetSnapshotAsync(default);
        Assert.DoesNotContain(snap.Workloads, w => w.Workload == "purview");
        var h = snap.Health.Single(x => x.Connector == GraphPostureSource.PurviewConnector);
        Assert.Equal("Error", h.State);
        Assert.Contains("403", h.ErrorMessage);
        Assert.Contains(snap.Workloads, w => w.Workload == "entra");
    }

    [Fact]
    public async Task One_forbidden_workload_is_isolated_and_reported_without_failing_the_rest()
    {
        var (src, _) = Build(p => p.StartsWith("/v1.0/deviceManagement") ? (HttpStatusCode.Forbidden, "{}") : Route(p));
        var snap = await src.GetSnapshotAsync(default);

        Assert.DoesNotContain(snap.Workloads, w => w.Workload == "intune");
        Assert.Contains(snap.Workloads, w => w.Workload == "entra");
        var h = snap.Health.Single(x => x.Connector == GraphPostureSource.IntuneConnector);
        Assert.Equal("Error", h.State);
        Assert.Contains("403", h.ErrorMessage);
    }

    [Fact]
    public async Task Missing_credentials_report_every_connector_as_error_not_a_crash()
    {
        var fake = new FakeGraph(Route);
        var http = new HttpClient(new ReadOnlyGuardHandler { InnerHandler = fake });
        var src = new GraphPostureSource(new GraphReader(http, null), new ArmReader(http, null), Options.Create(new GraphOptions()), TimeProvider.System);
        var snap = await src.GetSnapshotAsync(default);

        Assert.Empty(snap.Workloads);
        Assert.All(snap.Health, h => { Assert.Equal("Error", h.State); Assert.Contains("not configured", h.ErrorMessage); });
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void Connectors_project_contains_no_write_calls()
    {
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/HexaControl.Connectors"));
        var code = string.Join("\n", Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.EndsWith("ReadOnlyGuardHandler.cs"))
            .Select(File.ReadAllText));
        // The single reviewed POST is the read-only KQL query path in RestReader (allow-listed in ReadOnlyGuardHandler).
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(code, "HttpMethod.Post"));
        foreach (var bad in new[] { "HttpMethod.Put", "HttpMethod.Patch", "HttpMethod.Delete", "PostAsync", "PutAsync", "PatchAsync", "DeleteAsync", "ReadWrite" })
            Assert.DoesNotContain(bad, code);
    }
}
