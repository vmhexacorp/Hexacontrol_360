using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HexaControl.Core;
using HexaControl.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HexaControl.Api.Tests;

public sealed class CapturedLogs : ILoggerProvider
{
    public readonly List<string> Lines = [];
    public ILogger CreateLogger(string categoryName) => new Sink(this, categoryName);
    public void Dispose() { }
    private sealed class Sink(CapturedLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner.Lines) owner.Lines.Add($"{category}: {formatter(state, exception)} {exception}");
        }
    }
}

public sealed class ThrowingLlm : IAdvisorLlm
{
    public int Calls;
    public Task<LlmSelection> SelectAsync(LlmPrompt p, CancellationToken ct) { Calls++; throw new InvalidOperationException("The AI must not be called by the investigation."); }
    public Task<LlmNarration> NarrateAsync(NarrationPrompt p, CancellationToken ct) { Calls++; throw new InvalidOperationException("The AI must not be called by the investigation."); }
}

/// <summary>ENG-002 switched on, with fake people (Connectors:Mode=Mock) and one allowed group.</summary>
public sealed class SignInFactory : HexaFactory
{
    public const string Tenant = "tenant-test";
    public readonly CapturedLogs Logs = new();
    public readonly ThrowingLlm Llm = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Investigations:SignIn:Enabled", "true");
        builder.UseSetting("Investigations:SignIn:AllowedGroupIds:0", FakeSignInSource.AllowedGroup);
        builder.UseSetting("Investigations:SignIn:RequestsPerMinute", "1000");
        builder.UseSetting("Investigations:SignIn:DeviceCorrelation", "true");
        builder.UseSetting("Graph:TenantId", Tenant);
        builder.ConfigureLogging(l => l.AddProvider(Logs));
        builder.ConfigureServices(s => s.AddSingleton<IAdvisorLlm>(Llm));
    }
}

public sealed class SignInLimitFactory : HexaFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Investigations:SignIn:Enabled", "true");
        builder.UseSetting("Investigations:SignIn:AllowedGroupIds:0", FakeSignInSource.AllowedGroup);
        builder.UseSetting("Investigations:SignIn:RequestsPerMinute", "3");
    }
}

public class SignInApiTests(SignInFactory on, HexaFactory off, SignInLimitFactory limited)
    : IClassFixture<SignInFactory>, IClassFixture<HexaFactory>, IClassFixture<SignInLimitFactory>
{
    private const string Base = "/api/investigations/signin";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static string Yesterday => DateTime.UtcNow.Date.AddDays(-1).ToString("yyyy-MM-dd");
    private static object Search(string user, string? app = "teams") => new { subjectUserId = user, date = Yesterday, time = "05:00", halfWindowMinutes = 30, timeZone = "UTC", app };

    private static Task<HttpResponseMessage> Send(HexaFactory f, string? role, HttpMethod m, string url, object? body = null, string? user = null, string? tenant = null)
    {
        var req = new HttpRequestMessage(m, url);
        if (role is not null) req.Headers.Add("X-Dev-Role", role);
        if (user is not null) req.Headers.Add("X-Dev-User", user);
        if (tenant is not null) req.Headers.Add("X-Dev-Tenant", tenant);
        if (body is not null) req.Content = JsonContent.Create(body);
        return f.CreateClient().SendAsync(req);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();

    // ---- access control first ----

    [Fact]
    public async Task Off_by_default_every_route_says_not_enabled_and_status_shows_it()
    {
        var status = await Json(await Send(off, "Consultant", HttpMethod.Get, $"{Base}/status"));
        Assert.False(status.GetProperty("enabled").GetBoolean());
        foreach (var (m, url, body) in new (HttpMethod, string, object?)[]
                 { (HttpMethod.Post, $"{Base}/users/lookup", new { query = "alex" }), (HttpMethod.Post, $"{Base}/search", Search(FakeSignInSource.Alex)), (HttpMethod.Get, $"{Base}/events/1001?caseId=0123456789abcdef01234567", null) })
            Assert.Equal(HttpStatusCode.NotFound, (await Send(off, "ProductAdmin", m, url, body)).StatusCode);
    }

    [Fact]
    public async Task Anonymous_gets_401_and_a_viewer_gets_403_which_is_audited()   // test 7 (Viewer)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(on, null, HttpMethod.Post, $"{Base}/users/lookup", new { query = "alex" })).StatusCode);
        var denied = await Send(on, "Viewer", HttpMethod.Post, $"{Base}/users/lookup", new { query = "alex" }, user: "viewer-1");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.DoesNotContain("example.com", await denied.Content.ReadAsStringAsync());

        var status = await Json(await Send(on, "Viewer", HttpMethod.Get, $"{Base}/status"));
        Assert.True(status.GetProperty("enabled").GetBoolean());
        Assert.False(status.GetProperty("roleAllowed").GetBoolean());

        var audit = await Json(await Send(on, "ProductAdmin", HttpMethod.Get, $"{Base}/audit"));
        Assert.Contains(audit.EnumerateArray(), e => e.GetProperty("action").GetString() == "denied" && e.GetProperty("userObjectId").GetString() == "dev-user-viewer-1");
    }

    [Fact]
    public async Task A_token_from_another_tenant_is_refused_and_the_right_one_is_not()   // test 7 (other tenant)
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/users/lookup", new { query = "alex" }, tenant: "some-other-tenant")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/users/lookup", new { query = "alex" }, tenant: SignInFactory.Tenant)).StatusCode);
    }

    [Fact]
    public async Task Audit_is_read_by_Product_Admin_only_and_the_general_audit_list_hides_these_events_from_others()
    {
        await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", Search(FakeSignInSource.Alex), user: "audit-a");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(on, "Consultant", HttpMethod.Get, $"{Base}/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(on, "Viewer", HttpMethod.Get, $"{Base}/audit")).StatusCode);

        var asAdmin = await Send(on, "ProductAdmin", HttpMethod.Get, "/api/audit");
        var asViewer = await Send(on, "Viewer", HttpMethod.Get, "/api/audit");
        Assert.Contains("signin-investigation", await asAdmin.Content.ReadAsStringAsync());
        Assert.DoesNotContain("signin-investigation", await asViewer.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await Send(on, "Viewer", HttpMethod.Get, "/api/audit/verify")).StatusCode);
        Assert.True((await Json(await Send(on, "ProductAdmin", HttpMethod.Get, "/api/audit/verify"))).GetProperty("ok").GetBoolean());
    }

    // ---- the flow ----

    [Fact]
    public async Task Lookup_search_and_event_view_work_end_to_end_for_a_consultant()   // tests 1, 5
    {
        var lookup = await Json(await Send(on, "Consultant", HttpMethod.Post, $"{Base}/users/lookup", new { query = "alex" }));
        Assert.Equal(2, lookup.GetProperty("users").GetArrayLength());

        var res = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", Search(FakeSignInSource.Alex));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var c = await Json(res);
        Assert.Equal("ok", c.GetProperty("state").GetString());
        Assert.Equal("COMPLETE", c.GetProperty("evidenceStatus").GetString());
        Assert.Equal(3, c.GetProperty("events").GetArrayLength());
        Assert.Equal("NOT_DEPLOYED", c.GetProperty("changeStatus").GetString());
        Assert.StartsWith("Searching: Alex Example", c.GetProperty("interpretedScope").GetString());
        var caseId = c.GetProperty("caseId").GetString();

        var ev = await Json(await Send(on, "Consultant", HttpMethod.Get, $"{Base}/events/1001?caseId={caseId}"));
        Assert.Equal("Require compliant device (example)", ev.GetProperty("applied")[0].GetProperty("name").GetString());
        Assert.Equal("compliantDevice", ev.GetProperty("applied")[0].GetProperty("grantControls")[0].GetString());
        Assert.Equal(1, ev.GetProperty("reportOnly").GetArrayLength());
    }

    [Fact]
    public async Task Out_of_scope_and_unknown_people_get_the_same_403_and_nothing_about_them()   // test 7 (scope, unknown)
    {
        var a = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", Search(FakeSignInSource.Morgan));
        var b = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", Search(FakeSignInSource.Unknown));
        Assert.Equal(HttpStatusCode.Forbidden, a.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, b.StatusCode);
        var (ta, tb) = (await a.Content.ReadAsStringAsync(), await b.Content.ReadAsStringAsync());
        Assert.Equal(StripTrace(ta), StripTrace(tb));
        Assert.DoesNotContain("Morgan", ta + tb);
        Assert.DoesNotContain("example.com", ta + tb);
    }

    private static string StripTrace(string s) => System.Text.RegularExpressions.Regex.Replace(s, "\"traceId\":\"[^\"]*\"", "");

    [Fact]
    public async Task Another_users_case_is_a_404_just_like_a_missing_case()   // test 7 (another user's case)
    {
        var c = await Json(await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", Search(FakeSignInSource.Alex), user: "owner-1"));
        var caseId = c.GetProperty("caseId").GetString();
        var theirs = await Send(on, "Consultant", HttpMethod.Get, $"{Base}/events/1001?caseId={caseId}", user: "someone-else");
        var missing = await Send(on, "Consultant", HttpMethod.Get, $"{Base}/events/1001?caseId=0123456789abcdef01234567", user: "someone-else");
        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(StripTrace(await theirs.Content.ReadAsStringAsync()), StripTrace(await missing.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.OK, (await Send(on, "Consultant", HttpMethod.Get, $"{Base}/events/1001?caseId={caseId}", user: "owner-1")).StatusCode);
    }

    [Fact]
    public async Task Bad_input_is_a_400_with_a_plain_message()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/users/lookup", new { query = "a;b" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", new { subjectUserId = "nope", date = Yesterday })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", new { subjectUserId = FakeSignInSource.Alex, date = "2020-01-01", endDate = "2020-02-01" })).StatusCode);
    }

    [Fact]
    public async Task Identifiers_travel_in_the_body_not_the_query_string()
    {
        // A person id sent in the URL is ignored: the route has no such parameter, and the body is required.
        var res = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search?subjectUserId={FakeSignInSource.Alex}&date={Yesterday}", new { });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task The_routes_are_rate_limited_per_person()
    {
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++) codes.Add((await Send(limited, "Consultant", HttpMethod.Post, $"{Base}/users/lookup", new { query = "alex" }, user: "rate-1")).StatusCode);
        Assert.Equal(3, codes.Count(c => c == HttpStatusCode.OK));
        Assert.Equal(2, codes.Count(c => c == HttpStatusCode.TooManyRequests));
        Assert.Equal(HttpStatusCode.OK, (await Send(limited, "Consultant", HttpMethod.Post, $"{Base}/users/lookup", new { query = "alex" }, user: "rate-2")).StatusCode);
    }

    // ---- privacy: logs, audit, AI ----

    [Fact]
    public async Task Logs_and_audit_hold_no_user_name_ip_or_payload_and_the_AI_is_never_called()   // tests 12, 13
    {
        var c = await Json(await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", Search(FakeSignInSource.Alex), user: "priv-1"));
        await Send(on, "Consultant", HttpMethod.Get, $"{Base}/events/1001?caseId={c.GetProperty("caseId").GetString()}", user: "priv-1");
        await Send(on, "Consultant", HttpMethod.Post, $"{Base}/users/lookup", new { query = "alexis" }, user: "priv-1");
        await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", Search(FakeSignInSource.Morgan), user: "priv-1");

        var audit = await (await Send(on, "ProductAdmin", HttpMethod.Get, $"{Base}/audit")).Content.ReadAsStringAsync();
        string[] secrets = ["example.com", "Alex", "alex", "203.0.113", "Pune", "ALEX-LAPTOP", "Device is not in required", "Require compliant", "Teams"];
        foreach (var s in secrets) Assert.DoesNotContain(s, audit);
        Assert.Contains("\"action\":\"search\"", audit);
        Assert.Contains("\"action\":\"view\"", audit);
        Assert.Contains("\"action\":\"denied\"", audit);

        string log;
        lock (on.Logs.Lines) log = string.Join("\n", on.Logs.Lines);
        foreach (var s in secrets) Assert.DoesNotContain(s, log);
        Assert.Equal(0, on.Llm.Calls);
    }

    // ---- Phase 2: interpret, analyze, export, chat hand-off ----

    private async Task<string> NewCase(string user = "p2-a", string? person = null)
    {
        var c = await Json(await Send(on, "Consultant", HttpMethod.Post, $"{Base}/search", Search(person ?? FakeSignInSource.Alex), user: user));
        return c.GetProperty("caseId").GetString()!;
    }

    [Fact]
    public async Task Phase2_routes_follow_the_same_flag_role_and_tenant_rules()
    {
        foreach (var (m, url, body) in new (HttpMethod, string, object?)[]
                 { (HttpMethod.Post, $"{Base}/interpret", new { question = "Why was Sam Example blocked yesterday?" }), (HttpMethod.Post, $"{Base}/analyze", new { caseId = "0123456789abcdef01234567", signInIds = new[] { "1001" } }), (HttpMethod.Post, $"{Base}/0123456789abcdef01234567/export", new { format = "json" }) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await Send(off, "ProductAdmin", m, url, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(on, null, m, url, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(on, "Viewer", m, url, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(on, "Consultant", m, url, body, tenant: "some-other-tenant")).StatusCode);
        }
    }

    [Fact]
    public async Task Interpret_reads_a_question_into_fields_without_searching_or_calling_the_AI()
    {
        var r = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/interpret", new { question = "Why was Alex Example blocked from Teams yesterday around 10:30?", timeZone = "Asia/Kolkata" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var j = await Json(r);
        Assert.Equal("Alex Example", j.GetProperty("person").GetString());
        Assert.Equal("10:30", j.GetProperty("time").GetString());
        Assert.Equal("teams", j.GetProperty("app").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/interpret", new { question = new string('x', 400) })).StatusCode);
        Assert.Equal(0, on.Llm.Calls);
    }

    [Fact]
    public async Task Analyze_returns_the_diagnosis_and_refuses_other_peoples_cases_and_unknown_events()
    {
        var caseId = await NewCase("p2-own");
        var r = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/analyze", new { caseId, signInIds = new[] { "1001" } }, user: "p2-own");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var d = await Json(r);
        Assert.Equal("CONFIRMED", d.GetProperty("certainty").GetString());
        Assert.Contains("Require compliant device (example)", d.GetProperty("headline").GetString());
        Assert.True(d.GetProperty("recommendedChecks").GetArrayLength() <= 3);

        Assert.Equal(HttpStatusCode.NotFound, (await Send(on, "ProductAdmin", HttpMethod.Post, $"{Base}/analyze", new { caseId, signInIds = new[] { "1001" } }, user: "p2-intruder")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/analyze", new { caseId, signInIds = new[] { "nope" } }, user: "p2-own")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/analyze", new { caseId, signInIds = Array.Empty<string>() }, user: "p2-own")).StatusCode);
    }

    [Fact]
    public async Task Export_downloads_safe_files_leaves_out_IP_by_default_and_belongs_to_its_owner()
    {
        var caseId = await NewCase("p2-exp");
        await Send(on, "Consultant", HttpMethod.Post, $"{Base}/analyze", new { caseId, signInIds = new[] { "1001" } }, user: "p2-exp");

        var json = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/export", new { format = "json" }, user: "p2-exp");
        Assert.Equal(HttpStatusCode.OK, json.StatusCode);
        Assert.Equal("no-store", json.Headers.CacheControl?.ToString());
        Assert.Contains("nosniff", json.Headers.GetValues("X-Content-Type-Options"));
        Assert.Contains("default-src 'none'", json.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Matches(@"^signin-case-[0-9a-f]{8}-\d{8}\.json$", json.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var text = await json.Content.ReadAsStringAsync();
        Assert.DoesNotContain("203.0.113.9", text);

        var withIp = await (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/export", new { format = "csv", includeLocation = true }, user: "p2-exp")).Content.ReadAsStringAsync();
        Assert.Contains("203.0.113.9", withIp);

        var print = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/export", new { format = "print" }, user: "p2-exp");
        Assert.StartsWith("text/html", print.Content.Headers.ContentType!.MediaType + "");

        Assert.Equal(HttpStatusCode.NotFound, (await Send(on, "ProductAdmin", HttpMethod.Post, $"{Base}/{caseId}/export", new { format = "json" }, user: "p2-intruder")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/export", new { format = "pdf" }, user: "p2-exp")).StatusCode);
    }

    [Fact]
    public async Task Analyze_and_export_are_audited_without_personal_data_and_the_AI_stays_unused()
    {
        var caseId = await NewCase("p2-aud");
        await Send(on, "Consultant", HttpMethod.Post, $"{Base}/analyze", new { caseId, signInIds = new[] { "1001", "1002" } }, user: "p2-aud");
        await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/export", new { format = "json", includeLocation = true }, user: "p2-aud");
        var audit = await (await Send(on, "ProductAdmin", HttpMethod.Get, $"{Base}/audit")).Content.ReadAsStringAsync();
        Assert.Contains("\"action\":\"analyze\"", audit);
        Assert.Contains("\"action\":\"export\"", audit);
        foreach (var s in new[] { "example.com", "Alex", "203.0.113", "Pune", "Require compliant", "Teams" }) Assert.DoesNotContain(s, audit);
        string log;
        lock (on.Logs.Lines) log = string.Join("\n", on.Logs.Lines);
        foreach (var s in new[] { "example.com", "203.0.113", "Pune", "Require compliant" }) Assert.DoesNotContain(s, log);
        Assert.Equal(0, on.Llm.Calls);
    }

    [Fact]
    public async Task A_sign_in_question_in_the_chat_hands_over_to_the_screen_when_on_and_the_Viewer_is_still_refused()
    {
        var q = new { message = "Why was Alex Example blocked from Teams yesterday around 10:30?" };
        var ok = await Send(on, "Consultant", HttpMethod.Post, "/api/advisor/chat", q);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var a = (await Json(ok)).GetProperty("answer");
        Assert.Equal("INVESTIGATION", a.GetProperty("requestType").GetString());
        Assert.Contains(a.GetProperty("nextActions").EnumerateArray(), n => n.GetProperty("kind").GetString() == "open-signin");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(on, "Viewer", HttpMethod.Post, "/api/advisor/chat", q)).StatusCode);

        var old = await Send(off, "Consultant", HttpMethod.Post, "/api/advisor/chat", q);
        Assert.DoesNotContain("open-signin", await old.Content.ReadAsStringAsync());
        Assert.Equal(0, on.Llm.Calls);
    }

    // ---- Phase 3: follow-ups, device, change draft ----

    [Fact]
    public async Task Phase3_routes_follow_the_same_flag_role_and_tenant_rules_and_status_lists_the_questions()
    {
        var status = await Json(await Send(on, "Consultant", HttpMethod.Get, $"{Base}/status"));
        Assert.True(status.GetProperty("deviceCorrelation").GetBoolean());
        Assert.Equal(4, status.GetProperty("followUps").GetArrayLength());
        Assert.False((await Json(await Send(off, "Consultant", HttpMethod.Get, $"{Base}/status"))).GetProperty("deviceCorrelation").GetBoolean());

        var id = "0123456789abcdef01234567";
        foreach (var (m, url, body) in new (HttpMethod, string, object?)[]
                 { (HttpMethod.Get, $"{Base}/events/1001/device?caseId={id}", null), (HttpMethod.Post, $"{Base}/{id}/followup", new { key = "policies" }), (HttpMethod.Post, $"{Base}/{id}/change-draft", new { submit = false }) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await Send(off, "ProductAdmin", m, url, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(on, null, m, url, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(on, "Viewer", m, url, body)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(on, "Consultant", m, url, body, tenant: "some-other-tenant")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Send(on, "Consultant", m, url, body)).StatusCode);        // a case that does not exist
        }
    }

    [Fact]
    public async Task Follow_up_and_device_answers_come_only_from_the_callers_own_case()
    {
        var caseId = await NewCase("p3-own");
        var f = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/followup", new { key = "next", signInId = "1001" }, user: "p3-own");
        Assert.Equal(HttpStatusCode.OK, f.StatusCode);
        Assert.Contains("asked for more proof", (await Json(f)).GetProperty("answer").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/followup", new { key = "tell me everything" }, user: "p3-own")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(on, "ProductAdmin", HttpMethod.Post, $"{Base}/{caseId}/followup", new { key = "policies" }, user: "p3-intruder")).StatusCode);

        var d = await Json(await Send(on, "Consultant", HttpMethod.Get, $"{Base}/events/1001/device?caseId={caseId}", user: "p3-own"));
        Assert.Equal("ok", d.GetProperty("state").GetString());
        Assert.Equal("noncompliant", d.GetProperty("device").GetProperty("compliance").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(on, "ProductAdmin", HttpMethod.Get, $"{Base}/events/1001/device?caseId={caseId}", user: "p3-intruder")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(on, "Consultant", HttpMethod.Get, $"{Base}/events/9999/device?caseId={caseId}", user: "p3-own")).StatusCode);
    }

    [Fact]
    public async Task A_change_draft_is_previewed_then_submitted_to_the_approval_workflow_and_decided_by_someone_else()
    {
        var caseId = await NewCase("p3-draft");
        await Send(on, "Consultant", HttpMethod.Get, $"{Base}/events/1001/device?caseId={caseId}", user: "p3-draft");
        var early = await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/change-draft", new { submit = false }, user: "p3-draft");
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);                                              // analyse first
        await Send(on, "Consultant", HttpMethod.Post, $"{Base}/analyze", new { caseId, signInIds = new[] { "1001" } }, user: "p3-draft");

        var preview = await Json(await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/change-draft", new { submit = false }, user: "p3-draft"));
        Assert.False(preview.GetProperty("submitted").GetBoolean());
        Assert.False(preview.GetProperty("productionChange").GetBoolean());
        Assert.DoesNotContain("Alex", preview.GetRawText());
        Assert.Equal("signin-recommendation", preview.GetProperty("package").GetProperty("scenarioId").GetString());

        var sub = await Json(await Send(on, "Consultant", HttpMethod.Post, $"{Base}/{caseId}/change-draft", new { submit = true, note = "Please review" }, user: "p3-draft"));
        Assert.True(sub.GetProperty("submitted").GetBoolean());
        var crId = sub.GetProperty("requestId").GetString()!;
        var list = await (await Send(on, "ProductAdmin", HttpMethod.Get, "/api/changes", user: "p3-approver")).Content.ReadAsStringAsync();
        Assert.Contains(crId, list);

        // Separation of duties is proved in the Core tests; the dev host allows self-approval on purpose.
        var done = await Send(on, "ProductAdmin", HttpMethod.Post, $"/api/changes/{crId}/decision", new { decision = "approve", comment = "reviewed" }, user: "p3-approver");
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.False((await Json(done)).GetProperty("productionChange").GetBoolean());

        var audit = await (await Send(on, "ProductAdmin", HttpMethod.Get, $"{Base}/audit")).Content.ReadAsStringAsync();
        Assert.Contains("\"action\":\"change-draft\"", audit);
        Assert.Contains("\"action\":\"device\"", audit);
        foreach (var leak in new[] { "example.com", "Alex", "203.0.113", "ALEX-LAPTOP" }) Assert.DoesNotContain(leak, audit);
        Assert.Equal(0, on.Llm.Calls);
    }
}
