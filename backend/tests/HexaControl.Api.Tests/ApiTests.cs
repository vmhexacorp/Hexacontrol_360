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
        builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Mode"] = "Dev",
            ["Auth:DevDefaultRole"] = "", // anonymous unless a test sends X-Dev-Role
            ["Audit:Path"] = Path.Combine(Path.GetTempPath(), $"hc-api-audit-{Guid.NewGuid():N}.jsonl"),
        }));
    }
}

public sealed class ProductionFactory : HexaFactory { protected override string Env => "Production"; }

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

