using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HexaControl.Api.Tests;

public class HexaFactory : WebApplicationFactory<Program>
{
    protected virtual string Env => "Development";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Env);
        // UseSetting is visible to Program.cs's top-level config reads; AddInMemoryCollection is applied too late for those.
        builder.UseSetting("Auth:Mode", "Dev");
        // One audit file per test host. Read at service registration, before AddInMemoryCollection applies, so hosts running in parallel shared one file and raced.
        builder.UseSetting("Audit:Path", Path.Combine(Path.GetTempPath(), $"hc-api-audit-{Guid.NewGuid():N}.jsonl"));
        builder.UseSetting("AdvisorLlm:Mode", "Deterministic"); // read by Program.cs at startup; keeps tests off the real model
        builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Mode"] = "Dev",
            ["Auth:DevDefaultRole"] = "", // anonymous unless a test sends X-Dev-Role
            ["AdvisorLlm:Mode"] = "Deterministic", // never call the real model from tests, whatever appsettings.Development.json or user-secrets say
            ["Audit:Path"] = Path.Combine(Path.GetTempPath(), $"hc-api-audit-{Guid.NewGuid():N}.jsonl"),
        }));
    }
}

public sealed class ProductionFactory : HexaFactory { protected override string Env => "Production"; }

/// <summary>Switches user-level evidence on (decision D1), with the demo directory and invented sign-ins (Connectors:Mode=Mock).</summary>
public sealed class UserLevelFactory : HexaFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Advisor:UserLevelEvidence", "true");
    }
}

public class ApiTests(HexaFactory factory) : IClassFixture<HexaFactory>
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private Task<HttpResponseMessage> Send(string? role, HttpMethod method, string url, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (role is not null) req.Headers.Add("X-Dev-Role", role);
        if (body is not null) req.Content = JsonContent.Create(body);
        return factory.CreateClient().SendAsync(req);
    }

    private static readonly object Pa01 = new { scenarioId = "PA-01", scope = "finance", mode = "audit-warn-block" };

    // ---- authentication and roles ----
    [Fact]
    public async Task Healthz_is_anonymous_and_returns_no_data()
    {
        var r = await Send(null, HttpMethod.Get, "/healthz");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("", await r.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/api/tenant"), InlineData("/api/posture"), InlineData("/api/scenarios"), InlineData("/api/audit")]
    public async Task Anonymous_gets_401(string url) =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(null, HttpMethod.Get, url)).StatusCode);

    [Theory]
    [InlineData("Viewer"), InlineData("Consultant"), InlineData("ProductAdmin")]
    public async Task Every_role_can_read(string role)
    {
        foreach (var url in new[] { "/api/tenant", "/api/posture", "/api/posture/conflicts", "/api/posture/entra", "/api/scenarios",
                                    "/api/readiness", "/api/plan", "/api/approvals/package", "/api/audit", "/api/connectors", "/api/report/executive" })
            Assert.True((await Send(role, HttpMethod.Get, url)).IsSuccessStatusCode, $"{role} {url}");
    }

    [Fact]
    public async Task Unknown_role_is_rejected() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("Intern", HttpMethod.Get, "/api/posture")).StatusCode);

    [Theory]
    [InlineData("Viewer", HttpStatusCode.Forbidden)]
    [InlineData("Consultant", HttpStatusCode.OK)]
    [InlineData("ProductAdmin", HttpStatusCode.OK)]
    public async Task Approval_decision_requires_Consultant(string role, HttpStatusCode expected)
    {
        var r = await Send(role, HttpMethod.Post, "/api/approvals/decision", new { packageId = "PKG-FIN-AI-01", decision = "approve", comment = "ok" });
        Assert.Equal(expected, r.StatusCode);
    }

    [Theory]
    [InlineData("Viewer", HttpStatusCode.Forbidden)]
    [InlineData("Consultant", HttpStatusCode.Forbidden)]
    [InlineData("ProductAdmin", HttpStatusCode.NoContent)]
    public async Task Demo_reset_requires_ProductAdmin(string role, HttpStatusCode expected) =>
        Assert.Equal(expected, (await Send(role, HttpMethod.Post, "/api/demo/reset")).StatusCode);

    // ---- read-only invariants ----
    [Fact]
    public void No_route_accepts_PUT_PATCH_or_DELETE()
    {
        var methods = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Distinct().ToList();
        Assert.All(methods, m => Assert.Contains(m, new[] { "GET", "POST" }));
    }

    [Fact]
    public void Every_api_endpoint_requires_authorization()
    {
        var api = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api")).ToList();
        Assert.NotEmpty(api);
        Assert.All(api, e => Assert.NotEmpty(e.Metadata.GetOrderedMetadata<IAuthorizeData>()));
    }

    [Fact]
    public async Task Writes_to_data_routes_are_not_allowed()
    {
        foreach (var m in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await Send("ProductAdmin", m, "/api/posture")).StatusCode);
    }

    [Fact]
    public void Dev_auth_is_refused_outside_Development() =>
        Assert.Throws<InvalidOperationException>(() => new ProductionFactory().CreateClient());

    // ---- behaviour and contract ----
    [Fact]
    public async Task Posture_returns_seeded_values_in_camelCase()
    {
        var doc = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Get, "/api/posture")).Content.ReadAsStringAsync());
        Assert.Equal(72, doc.RootElement.GetProperty("overallScore").GetInt32());
        Assert.Equal(23, doc.RootElement.GetProperty("prioritizedGaps").GetInt32());
        Assert.Equal(5, doc.RootElement.GetProperty("workloads").GetArrayLength());
    }

    [Fact]
    public async Task Unknown_workload_is_404() =>
        Assert.Equal(HttpStatusCode.NotFound, (await Send("Viewer", HttpMethod.Get, "/api/posture/nope")).StatusCode);

    [Fact]
    public async Task Advisor_PA01_returns_the_golden_envelope()
    {
        var doc = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Post, "/api/advisor/analyse", Pa01)).Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal(82, root.GetProperty("readiness").GetProperty("score").GetInt32());
        Assert.Equal(3, root.GetProperty("readiness").GetProperty("prerequisites").GetInt32());
        Assert.Equal(1, root.GetProperty("readiness").GetProperty("conflicts").GetInt32());
        Assert.True(root.GetProperty("adminReviewRequired").GetBoolean());
        Assert.Equal("recommendation-only", root.GetProperty("mode").GetString());
        Assert.Equal(126, root.GetProperty("scope").GetProperty("users").GetInt32());
    }

    [Fact]
    public async Task Unsupported_prompt_returns_422_problem_with_supported_scenarios()
    {
        var r = await Send("Viewer", HttpMethod.Post, "/api/advisor/analyse", new { prompt = "Wipe all devices", scope = "finance", mode = "audit-only" });
        Assert.Equal((HttpStatusCode)422, r.StatusCode);
        var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("supportedScenarios").GetArrayLength() >= 3);
    }

    [Fact]
    public async Task Chat_in_default_Deterministic_mode_returns_engine_result_without_any_llm()
    {
        var r = await Send("Viewer", HttpMethod.Post, "/api/advisor/chat", new { message = "Protect Finance documents from public AI websites", scope = "finance" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var root = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("deterministic", root.GetProperty("source").GetString());
        Assert.Equal("PA-01", root.GetProperty("result").GetProperty("scenarioId").GetString());
        Assert.True(root.GetProperty("result").GetProperty("adminReviewRequired").GetBoolean());
    }

    [Fact]
    public async Task Chat_returns_the_answer_card_alongside_the_old_fields()
    {
        var r = await Send("Viewer", HttpMethod.Post, "/api/advisor/chat", new { message = "Protect Finance documents from public AI websites", scope = "finance" });
        var a = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("answer");
        Assert.Equal("CHANGE_DRAFT", a.GetProperty("requestType").GetString());
        Assert.Equal("answered", a.GetProperty("status").GetString());
        Assert.True(a.GetProperty("evidence").GetArrayLength() > 0);
    }

    [Fact]
    public async Task User_level_question_is_403_for_Viewer_and_unsupported_for_Consultant()
    {
        var q = new { message = "Which licences are assigned to Finance?" };
        var viewer = await Send("Viewer", HttpMethod.Post, "/api/advisor/chat", q);
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        var consultant = await Send("Consultant", HttpMethod.Post, "/api/advisor/chat", q);
        Assert.Equal(HttpStatusCode.OK, consultant.StatusCode);
        var a = JsonDocument.Parse(await consultant.Content.ReadAsStringAsync()).RootElement.GetProperty("answer");
        Assert.Equal("TENANT_QUERY", a.GetProperty("requestType").GetString());
        Assert.Equal("unsupported", a.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Chat_unsupported_text_lists_scenarios_and_empty_message_is_400()
    {
        var ok = await Send("Viewer", HttpMethod.Post, "/api/advisor/chat", new { message = "Wipe all devices" });
        var root = JsonDocument.Parse(await ok.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("out_of_scope", root.GetProperty("intent").GetString());
        Assert.True(root.GetProperty("supportedScenarios").GetArrayLength() >= 3);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("Viewer", HttpMethod.Post, "/api/advisor/chat", new { message = " " })).StatusCode);
    }

    [Fact]
    public async Task Chat_requires_authentication() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(null, HttpMethod.Post, "/api/advisor/chat", new { message = "hi" })).StatusCode);

    [Fact]
    public async Task Bad_scope_is_400() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("Viewer", HttpMethod.Post, "/api/advisor/analyse", new { scenarioId = "PA-01", scope = "x" })).StatusCode);

    [Fact]
    public async Task Draft_and_impact_endpoints_work_without_any_write_path()
    {
        var draft = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Post, "/api/advisor/policy-draft", Pa01)).Content.ReadAsStringAsync());
        Assert.Equal("DRAFT, NOT DEPLOYED", draft.RootElement.GetProperty("label").GetString());
        var impact = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Post, "/api/advisor/impact-preview", Pa01)).Content.ReadAsStringAsync());
        Assert.Equal(113, impact.RootElement.GetProperty("devicesReady").GetInt32());
    }

    [Fact]
    public async Task Session_flow_validate_plan_connect_decide_audit_reset()
    {
        await Send("ProductAdmin", HttpMethod.Post, "/api/demo/reset");

        var ready = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Post, "/api/readiness/validate")).Content.ReadAsStringAsync());
        Assert.Equal("Partial", ready.RootElement.GetProperty("rows")[2].GetProperty("readiness").GetString());
        var again = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Get, "/api/readiness")).Content.ReadAsStringAsync());
        Assert.True(again.RootElement.GetProperty("validated").GetBoolean());

        var plan = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Post, "/api/plan/generate")).Content.ReadAsStringAsync());
        Assert.Equal(4, plan.RootElement.GetProperty("timeline").GetArrayLength());

        var conn = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Post, "/api/connectors/simulate-connection")).Content.ReadAsStringAsync());
        Assert.All(conn.RootElement.EnumerateArray(), c => Assert.Equal("Healthy", c.GetProperty("state").GetString()));

        var d = await Send("Consultant", HttpMethod.Post, "/api/approvals/decision", new { packageId = "PKG-FIN-AI-01", decision = "approve", comment = "pilot" });
        var dj = JsonDocument.Parse(await d.Content.ReadAsStringAsync());
        Assert.Equal("Pilot approved in demo. No production change performed.", dj.RootElement.GetProperty("outcome").GetString());
        Assert.False(dj.RootElement.GetProperty("productionChange").GetBoolean());

        var audit = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Get, "/api/audit")).Content.ReadAsStringAsync());
        Assert.Equal(1, audit.RootElement.GetArrayLength());
        Assert.Equal("Dev Consultant", audit.RootElement[0].GetProperty("userDisplayName").GetString());

        await Send("ProductAdmin", HttpMethod.Post, "/api/demo/reset");
        var cleared = JsonDocument.Parse(await (await Send("Viewer", HttpMethod.Get, "/api/audit")).Content.ReadAsStringAsync());
        Assert.Equal(0, cleared.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task Invalid_decision_is_400()
    {
        var r = await Send("Consultant", HttpMethod.Post, "/api/approvals/decision", new { packageId = "PKG-FIN-AI-01", decision = "deploy" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task Executive_report_is_branded_html_with_the_synthetic_notice()
    {
        var r = await Send("Viewer", HttpMethod.Get, "/api/report/executive");
        Assert.StartsWith("text/html", r.Content.Headers.ContentType!.MediaType);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Synthetic demo data", html);
        Assert.Contains("Hexa<span>Control 360</span>", html);
    }
}



public class UserLevelApiTests(UserLevelFactory on, HexaFactory off) : IClassFixture<UserLevelFactory>, IClassFixture<HexaFactory>
{
    private static Task<HttpResponseMessage> Send(HexaFactory f, string? role, HttpMethod method, string url, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (role is not null) req.Headers.Add("X-Dev-Role", role);
        if (body is not null) req.Content = JsonContent.Create(body);
        return f.CreateClient().SendAsync(req);
    }

    [Fact]
    public async Task Lookup_is_Consultant_only_and_off_by_default()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(on, "Viewer", HttpMethod.Get, "/api/advisor/lookup?type=user&q=alex")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(on, null, HttpMethod.Get, "/api/advisor/lookup?type=user&q=alex")).StatusCode);
        var flagOff = await Send(off, "Consultant", HttpMethod.Get, "/api/advisor/lookup?type=user&q=alex");
        Assert.Equal(HttpStatusCode.Forbidden, flagOff.StatusCode);
        Assert.Contains("switched off", await flagOff.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("type=user&q=a")]
    [InlineData("type=folder&q=alex")]
    [InlineData("type=user&q=x%27%20or%201%20eq%201%3B")]
    public async Task Lookup_rejects_bad_input(string query) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(on, "Consultant", HttpMethod.Get, "/api/advisor/lookup?" + query)).StatusCode);

    [Fact]
    public async Task Lookup_finds_the_invented_people()
    {
        var r = await Send(on, "Consultant", HttpMethod.Get, "/api/advisor/lookup?type=user&q=alex");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var items = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("items");
        Assert.Equal("Alex Example", items[0].GetProperty("label").GetString());
    }

    [Fact]
    public async Task Sign_in_investigation_works_end_to_end_and_the_audit_has_no_names()
    {
        var body = new
        {
            message = "Why could @Alex Example not sign in to Teams yesterday?",
            scope = "finance", mode = "audit-warn-block", timeZone = "Asia/Kolkata",
            picked = new[] { new { type = "user", id = "11111111-1111-4111-8111-111111111111", label = "Alex Example" } },
        };
        var r = await Send(on, "Consultant", HttpMethod.Post, "/api/advisor/chat", body);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var a = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("answer");
        Assert.Equal("INVESTIGATION", a.GetProperty("requestType").GetString());
        Assert.Equal("confirmed", a.GetProperty("confidence").GetString());
        Assert.Contains("compliant device", a.GetProperty("headline").GetString());
        Assert.Contains(a.GetProperty("blocks").EnumerateArray(), b => b.GetProperty("kind").GetString() == "Timeline" && b.GetProperty("timeline").GetArrayLength() == 3);

        var audit = await (await Send(on, "Consultant", HttpMethod.Get, "/api/audit")).Content.ReadAsStringAsync();
        Assert.Contains("investigation", audit);
        Assert.DoesNotContain("Alex", audit);
        Assert.DoesNotContain("11111111-1111-4111", audit);
    }

    private static Task<HttpResponseMessage> As(HexaFactory f, string role, string user, HttpMethod m, string url, object? body = null)
    {
        var req = new HttpRequestMessage(m, url);
        req.Headers.Add("X-Dev-Role", role); req.Headers.Add("X-Dev-User", user);
        if (body is not null) req.Content = JsonContent.Create(body);
        return f.CreateClient().SendAsync(req);
    }

    private static readonly object FinanceLicences = new
    {
        message = "Which licences are assigned to @Finance Example?", scope = "finance", mode = "audit-warn-block",
        picked = new[] { new { type = "group", id = "33333333-3333-4333-8333-333333333333", label = "Finance Example" } },
    };

    private async Task<string> AskLicences(string user)
    {
        var r = await As(on, "Consultant", user, HttpMethod.Post, "/api/advisor/chat", FinanceLicences);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var a = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("answer");
        Assert.Equal("TENANT_QUERY", a.GetProperty("requestType").GetString());
        Assert.Contains("7 of 8 people", a.GetProperty("headline").GetString());
        return a.GetProperty("exportId").GetString()!;
    }

    [Fact]
    public async Task Licence_export_is_a_csv_download_of_your_own_answer_and_is_audited()
    {
        var id = await AskLicences("anna");
        var r = await As(on, "Consultant", "anna", HttpMethod.Get, $"/api/advisor/answers/{id}/export?format=csv");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.StartsWith("text/csv", r.Content.Headers.ContentType!.ToString());
        Assert.Contains("licences-", r.Content.Headers.ContentDisposition!.FileName);
        Assert.Contains("no-store", r.Headers.CacheControl!.ToString());
        var bytes = await r.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);                 // BOM so Excel reads UTF-8
        var csv = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.StartsWith("Name,Sign-in name,Account,Licences,Turned-off parts,Note\r\n", csv);
        Assert.Equal(9, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);   // header + 8 people

        var audit = await (await As(on, "Consultant", "anna", HttpMethod.Get, "/api/audit")).Content.ReadAsStringAsync();
        Assert.Contains("\"export\"", audit); Assert.Contains("\"lookup\"", audit);
        Assert.DoesNotContain("Finance", audit); Assert.DoesNotContain("example.com", audit);
    }

    [Fact]
    public async Task Nobody_can_download_or_page_someone_elses_answer()
    {
        var id = await AskLicences("carol");
        Assert.Equal(HttpStatusCode.NotFound, (await As(on, "Consultant", "dave", HttpMethod.Get, $"/api/advisor/answers/{id}/export")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(on, "Consultant", "dave", HttpMethod.Get, $"/api/advisor/answers/{id}/rows?offset=0")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await As(on, "Consultant", "carol", HttpMethod.Get, $"/api/advisor/answers/{id}/rows?offset=0")).StatusCode);
    }

    [Fact]
    public async Task Export_and_rows_are_Consultant_only_and_reject_bad_input()
    {
        var id = await AskLicences("erin");
        Assert.Equal(HttpStatusCode.Forbidden, (await As(on, "Viewer", "erin", HttpMethod.Get, $"/api/advisor/answers/{id}/export")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(on, "Viewer", "erin", HttpMethod.Get, $"/api/advisor/answers/{id}/rows")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await As(on, "Consultant", "erin", HttpMethod.Get, $"/api/advisor/answers/{id}/export?format=xlsx")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(on, "Consultant", "erin", HttpMethod.Get, "/api/advisor/answers/not-an-id/export")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(off, "Consultant", "erin", HttpMethod.Get, $"/api/advisor/answers/{id}/export")).StatusCode);   // flag off
    }

    [Fact]
    public async Task Rows_returns_the_requested_page_and_the_total()
    {
        var id = await AskLicences("frank");
        var r = await As(on, "Consultant", "frank", HttpMethod.Get, $"/api/advisor/answers/{id}/rows?offset=5");
        var root = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(8, root.GetProperty("total").GetInt32());
        Assert.Equal(3, root.GetProperty("rows").GetArrayLength());
        Assert.Equal(5, root.GetProperty("offset").GetInt32());
    }

    [Fact]
    public async Task Windows_compliance_report_end_to_end_with_csv_that_matches_the_filter_and_an_audit_without_names()
    {
        object Body(string text, object? ctx = null) => new { message = text, scope = "finance", mode = "audit-warn-block", context = ctx, previousType = ctx is null ? null : "REPORT" };
        var r = await As(on, "Consultant", "gina", HttpMethod.Post, "/api/advisor/chat", Body("Generate Windows Intune compliance report"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var a = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("answer");
        Assert.Equal("REPORT", a.GetProperty("requestType").GetString());
        Assert.Contains("12 Windows devices", a.GetProperty("headline").GetString());
        Assert.Equal("devices", a.GetProperty("context").GetProperty("topic").GetString());

        var f = await As(on, "Consultant", "gina", HttpMethod.Post, "/api/advisor/chat",
            Body("Show only non-compliant devices", new { topic = "devices", filter = "" }));
        var fa = JsonDocument.Parse(await f.Content.ReadAsStringAsync()).RootElement.GetProperty("answer");
        var id = fa.GetProperty("exportId").GetString();

        var csvRes = await As(on, "Consultant", "gina", HttpMethod.Get, $"/api/advisor/answers/{id}/export?format=csv");
        Assert.Equal(HttpStatusCode.OK, csvRes.StatusCode);
        Assert.Matches(@"^windows-compliance-\d{8}\.csv$", csvRes.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var csv = await csvRes.Content.ReadAsStringAsync();
        Assert.Equal(3, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);         // header + 2 non-compliant

        var audit = await (await As(on, "Consultant", "gina", HttpMethod.Get, "/api/audit")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("LAPTOP", audit); Assert.DoesNotContain("example.com", audit);

        Assert.Equal(HttpStatusCode.NotFound, (await As(on, "Consultant", "hugo", HttpMethod.Get, $"/api/advisor/answers/{id}/export")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(on, "Viewer", "gina", HttpMethod.Post, "/api/advisor/chat", Body("Generate Windows Intune compliance report"))).StatusCode);
    }

    [Fact]
    public async Task Block_a_website_flow_works_for_any_role_and_the_domain_travels_into_the_approval_package()
    {
        static object Body(string text, object? ctx = null) => new { message = text, scope = "finance", mode = "audit-warn-block", context = ctx, previousType = ctx is null ? null : "CHANGE_DRAFT" };
        async Task<JsonElement> Say(string role, string text, object? ctx = null)
        {
            var r = await Send(off, role, HttpMethod.Post, "/api/advisor/chat", Body(text, ctx));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("answer");
        }
        var q1 = await Say("Viewer", "Block example.com");                                       // not user-level: a Viewer may use it, with the flag off
        Assert.Equal("needs_clarification", q1.GetProperty("status").GetString());
        var ctx1 = JsonSerializer.Deserialize<object>(q1.GetProperty("context").GetRawText());
        var q2 = await Say("Viewer", "Finance users · 126", ctx1);
        var q3 = await Say("Viewer", "Stop people opening it", JsonSerializer.Deserialize<object>(q2.GetProperty("context").GetRawText()));
        var done = await Say("Viewer", "Audit only", JsonSerializer.Deserialize<object>(q3.GetProperty("context").GetRawText()));
        var policy = done.GetProperty("blocks").EnumerateArray().Single(b => b.GetProperty("kind").GetString() == "PolicyDraft").GetProperty("policy");
        Assert.Equal("PA-11", policy.GetProperty("scenarioId").GetString());
        Assert.Equal("example.com", policy.GetProperty("target").GetString());

        // The draft, impact and submit calls take the domain from the request and validate it again on the server.
        var draft = await Send(off, "Viewer", HttpMethod.Post, "/api/advisor/policy-draft", new { scenarioId = "PA-11", scope = "finance", mode = "audit-only", target = "example.com" });
        Assert.Contains("Block example.com", await draft.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(off, "Viewer", HttpMethod.Post, "/api/advisor/policy-draft", new { scenarioId = "PA-11", scope = "finance", mode = "audit-only" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(off, "Consultant", HttpMethod.Post, "/api/changes", new { scenarioId = "PA-11", scope = "finance", mode = "audit-only", target = "x;y" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(off, "Viewer", HttpMethod.Post, "/api/changes", new { scenarioId = "PA-11", scope = "finance", mode = "audit-only", target = "example.com" })).StatusCode);
        var sub = await Send(off, "Consultant", HttpMethod.Post, "/api/changes", new { scenarioId = "PA-11", scope = "finance", mode = "audit-only", target = "example.com" });
        Assert.True(sub.StatusCode == HttpStatusCode.Created, $"{sub.StatusCode}: {await sub.Content.ReadAsStringAsync()}");
        var pkg = JsonDocument.Parse(await sub.Content.ReadAsStringAsync()).RootElement.GetProperty("request").GetProperty("package");
        Assert.Equal("example.com", pkg.GetProperty("target").GetString());
        Assert.Equal("Block example.com", pkg.GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_Viewer_cannot_ask_about_a_person()
    {
        var r = await Send(on, "Viewer", HttpMethod.Post, "/api/advisor/chat", new { message = "Why could @Alex Example not sign in to Teams yesterday?" });
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }
}
