using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using HexaControl.Connectors;
using HexaControl.Connectors.Graph;
using HexaControl.Core;
using HexaControl.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace HexaControl.Core.Tests;

/// <summary>Phase 2 of the Policy Advisor spec: sign-in troubleshooting. Invented identities only (example.com).</summary>
public class InvestigationTests
{
    private static readonly SeedData Seed = SeedLoader.Load(FindSeed());
    private static readonly AdvisorEngine Engine = new(Seed.Catalogue);
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);   // 15:30 in Asia/Kolkata

    private static string FindSeed()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "data", "seed"))) d = d.Parent;
        return Path.Combine(d!.FullName, "data", "seed");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    private sealed class RecordingAudit : IAuditStore
    {
        public readonly List<AuditEvent> Events = [];
        public void Append(AuditEvent e) => Events.Add(e);
        public IReadOnlyList<AuditEvent> List() => Events;
        public void ClearForDemoReset() => Events.Clear();
    }

    private sealed class RecordingLlm : IAdvisorLlm
    {
        public readonly StringBuilder Payload = new();
        public int Calls;
        public Task<LlmSelection> SelectAsync(LlmPrompt p, CancellationToken ct)
        {
            Calls++; Payload.AppendLine(JsonSerializer.Serialize(p));
            return Task.FromResult(new LlmSelection(LlmIntents.Recommend, "PA-01", "Protect the data for {group1}.", null, 10));
        }
        public Task<LlmNarration> NarrateAsync(NarrationPrompt p, CancellationToken ct) { Calls++; Payload.AppendLine(JsonSerializer.Serialize(p)); throw new HttpRequestException("no narration"); }
    }

    private sealed class FixedReader(SignInResult result) : ISignInReader
    {
        public int Calls;
        public Task<SignInResult> ReadAsync(string userId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) { Calls++; return Task.FromResult(result); }
    }

    private static (AdvisorChatService Chat, RecordingAudit Audit, RecordingLlm Llm) Build(ISignInReader reader, bool flag = true)
    {
        var audit = new RecordingAudit();
        var clock = new FixedClock(Now);
        var demo = new DemoService(Seed, Engine, audit, clock);
        var llm = new RecordingLlm();
        var chat = new AdvisorChatService(demo, new AdvisorLlmOptions { Mode = AdvisorLlmModes.LlmWithFallback }, clock,
            NullLogger<AdvisorChatService>.Instance, llm, null, new AdvisorFeatureOptions { UserLevelEvidence = flag },
            new InvestigationService(reader, audit, clock));
        return (chat, audit, llm);
    }

    private static readonly PickedEntity Alex = new("user", DemoDirectory.AlexId.ToString(), "Alex Example");
    private static readonly PickedEntity Priya = new("user", DemoDirectory.PriyaId.ToString(), "Priya Example");

    private static ChatRequest Ask(string text, PickedEntity? who = null, AnswerContext? ctx = null, string? prev = null) =>
        new(text, null, null, null, who is null ? null : [who], "Asia/Kolkata", ctx, prev);

    // ---- Time range ----

    [Fact]
    public void Yesterday_is_the_whole_previous_day_in_the_browsers_time_zone()
    {
        var r = TimeRangeParser.Parse("why could she not sign in yesterday", "Asia/Kolkata", Now, out var err)!;
        Assert.Null(err);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.FromHours(5.5)), r.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.FromHours(5.5)), r.To);
        Assert.Contains("Asia/Kolkata", r.Describe());
        Assert.Contains("UTC+05:30", r.Describe());
    }

    [Fact]
    public void Unknown_time_zone_falls_back_to_UTC_and_says_so()
    {
        var r = TimeRangeParser.Parse("yesterday", "Mars/Olympus", Now, out _)!;
        Assert.True(r.ZoneFellBack);
        Assert.Equal("UTC", r.Zone);
    }

    [Theory]
    [InlineData("last 7 days", 7)]
    [InlineData("in the last 30 days", 30)]
    [InlineData("last week", 7)]
    public void Relative_ranges_are_recognised(string text, int days)
    {
        var r = TimeRangeParser.Parse(text, "UTC", Now, out var err)!;
        Assert.Null(err);
        Assert.Equal(days, (int)(r.To - r.From).TotalDays);
    }

    [Fact]
    public void A_range_longer_than_the_retention_limit_is_refused_and_no_range_is_null()
    {
        Assert.Null(TimeRangeParser.Parse("last 90 days", "UTC", Now, out var err));
        Assert.Contains("30 days", err);
        Assert.Null(TimeRangeParser.Parse("why could she not sign in", "UTC", Now, out var err2));
        Assert.Null(err2);
    }

    [Theory]
    [InlineData("and last week?", true)]
    [InlineData("yesterday", true)]
    [InlineData("last 3 days", true)]
    [InlineData("Block example.com", false)]
    public void A_time_phrase_alone_is_a_follow_up(string text, bool expected) => Assert.Equal(expected, TimeRangeParser.TimeOnly.IsMatch(text));

    // ---- Input safety ----

    [Theory]
    [InlineData("user", "alex", true)]
    [InlineData("user", "O'Brien", true)]
    [InlineData("user", "a", false)]
    [InlineData("user", "x' or 1 eq 1 --;", false)]
    [InlineData("user", "<script>", false)]
    [InlineData("folder", "alex", false)]
    public void Lookup_queries_are_validated(string type, string q, bool ok) => Assert.Equal(ok, LookupQuery.TryValidate(type, q, out _, out _));

    [Fact]
    public void OData_literals_double_single_quotes() => Assert.Equal("'O''Brien'", ODataSafe.Literal("O'Brien"));

    // ---- The flow (acceptance test 1) ----

    [Fact]
    public async Task Alex_blocked_from_Teams_yesterday_gets_a_confirmed_cause_a_timeline_and_checks()
    {
        var (chat, audit, llm) = Build(new DemoSignInReader());
        var r = await chat.ChatAsync(Ask("Why could @Alex Example not sign in to Teams yesterday?", Alex), "caller-oid", default, true);
        var a = r.Answer!;

        Assert.Equal(RequestTypes.Investigation, a.RequestType);
        Assert.Equal(AnswerStatus.Answered, a.Status);
        Assert.Equal(Confidence.Confirmed, a.Confidence);
        Assert.Contains("a compliant device is required", a.Headline);
        Assert.Contains("3 of 3", a.Headline);                       // Outlook success is filtered out: this is about Teams

        var timeline = a.Blocks.Single(b => b.Kind == "Timeline").Timeline!;
        Assert.Equal(3, timeline.Count);
        Assert.All(timeline, t => Assert.Equal("bad", t.Status));
        Assert.Contains("Require compliant device for Microsoft 365", timeline[0].Detail);   // the policy that blocked it
        Assert.Contains("Error code 53000", timeline[0].Detail);       // the exact error, for the engineer
        Assert.Contains(a.Blocks, b => b.Kind == "Steps" && b.Items!.Any(i => i.Contains("compliant in Intune")));

        var ev = a.Evidence.Single();
        Assert.Contains("yesterday", ev.Scope);
        Assert.Contains(ev.Limits, l => l.Contains("Asia/Kolkata") && l.Contains("21 Dec 2026"));
        Assert.Contains(ev.Limits, l => l.Contains("interactive"));
        Assert.Empty(ev.MissingPermissions);
        Assert.Equal("teams", a.Context.App);
        Assert.NotNull(a.Context.From);

        Assert.Equal(0, llm.Calls);                                  // never reaches the AI
        var e = Assert.Single(audit.Events);                         // audited: who, what kind, hashed target, rows, outcome
        Assert.Equal("investigation", e.Decision);
        Assert.Equal("caller-oid", e.UserObjectId);
        Assert.Equal("rows=3", e.Comment);
        Assert.Equal("answered", e.Outcome);
        var everything = JsonSerializer.Serialize(audit.Events);
        Assert.DoesNotContain("Alex", everything);
        Assert.DoesNotContain(DemoDirectory.AlexId.ToString(), everything);
    }

    [Fact]
    public async Task No_events_says_so_with_the_limits_and_never_guesses_a_cause()
    {
        var (chat, _, _) = Build(new DemoSignInReader());
        var a = (await chat.ChatAsync(Ask("Why could @Priya Example not sign in to Teams yesterday?", Priya), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.Answered, a.Status);
        Assert.Equal(Confidence.Unknown, a.Confidence);
        Assert.StartsWith("No sign-in attempts were found", a.Headline);
        Assert.Contains(a.Unknowns, u => u.Contains("Nothing here shows why"));
        Assert.Contains(a.Unknowns, u => u.Contains("30 days"));
        Assert.DoesNotContain(a.Blocks, b => b.Kind == "Timeline");
    }

    [Fact]
    public async Task A_refused_permission_is_reported_as_missing_access_not_as_no_results()
    {
        var denied = new SignInResult([], ["AuditLog.Read.All", "Directory.Read.All"], ["Reading sign-in logs also needs Entra ID P1 or P2."], false, false);
        var (chat, audit, _) = Build(new FixedReader(denied));
        var a = (await chat.ChatAsync(Ask("Why could @Alex Example not sign in to Teams yesterday?", Alex), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.Partial, a.Status);
        Assert.Contains("AuditLog.Read.All", a.Headline);
        Assert.DoesNotContain("No sign-in attempts were found", a.Headline);
        Assert.Contains("AuditLog.Read.All", a.Evidence.Single().MissingPermissions);
        Assert.Contains(a.Unknowns, u => u.Contains("not the same as"));
        Assert.Equal("partial", Assert.Single(audit.Events).Outcome);
    }

    [Fact]
    public async Task Without_a_picked_person_it_asks_to_pick_and_reads_nothing()
    {
        var reader = new FixedReader(new SignInResult([], [], [], false, false));
        var (chat, audit, llm) = Build(reader);
        var r = await chat.ChatAsync(Ask("Why could alex.example not sign in to Teams yesterday?"), "c", default, true);
        Assert.Equal(AnswerStatus.NeedsClarification, r.Answer!.Status);
        Assert.Contains("Type @", r.Answer.Headline);
        Assert.Equal(0, reader.Calls); Assert.Equal(0, llm.Calls); Assert.Empty(audit.Events);
    }

    [Fact]
    public async Task Without_a_time_range_it_asks_with_choices_and_keeps_the_app()
    {
        var (chat, _, _) = Build(new DemoSignInReader());
        var a = (await chat.ChatAsync(Ask("Why could @Alex Example not sign in to Teams?", Alex), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.NeedsClarification, a.Status);
        Assert.Equal(3, a.NextActions.Count);
        Assert.Equal("teams", a.Context.App);
    }

    [Fact]
    public async Task A_follow_up_keeps_the_app_and_uses_the_new_range()
    {
        var (chat, _, _) = Build(new DemoSignInReader());
        var first = (await chat.ChatAsync(Ask("Why could @Alex Example not sign in to Teams yesterday?", Alex), "c", default, true)).Answer!;
        var follow = (await chat.ChatAsync(Ask("and last week?", Alex, first.Context, first.RequestType), "c", default, true)).Answer!;
        Assert.Equal(RequestTypes.Investigation, follow.RequestType);
        Assert.Equal("teams", follow.Context.App);
        Assert.Contains("the last 7 days", follow.Evidence.Single().Scope);
        Assert.Contains("3 of 3", follow.Headline);
    }

    [Fact]
    public async Task A_too_long_range_is_a_400_style_error()
    {
        var (chat, _, _) = Build(new DemoSignInReader());
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => chat.ChatAsync(Ask("Why could @Alex Example not sign in to Teams in the last 90 days?", Alex), "c", default, true));
        Assert.Contains("30 days", ex.Message);
    }

    [Fact]
    public async Task Flag_off_and_Viewer_never_read_anything()
    {
        var reader = new FixedReader(new SignInResult([], [], [], false, false));
        var off = Build(reader, flag: false);
        var a = (await off.Chat.ChatAsync(Ask("Why could @Alex Example not sign in to Teams yesterday?", Alex), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.Unsupported, a.Status);
        Assert.Contains(a.Unknowns, u => u.Contains("switched off"));
        await Assert.ThrowsAsync<UserLevelForbiddenException>(() =>
            Build(reader).Chat.ChatAsync(Ask("Why could @Alex Example not sign in to Teams yesterday?", Alex), "c", default, false));
        Assert.Equal(0, reader.Calls);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("")]
    public async Task A_picked_item_must_have_a_real_id(string id)
    {
        var (chat, _, _) = Build(new DemoSignInReader());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            chat.ChatAsync(Ask("Why could @X not sign in to Teams yesterday?", new PickedEntity("user", id, "X Y")), "c", default, true));
    }

    // ---- Names never reach the AI (spec 5.2 to 5.4) ----

    [Fact]
    public async Task A_picked_group_name_is_replaced_before_the_AI_sees_it_and_restored_for_the_user()
    {
        var (chat, _, llm) = Build(new DemoSignInReader());
        var finance = new PickedEntity("group", DemoDirectory.FinanceId.ToString(), "Finance Example");
        var r = await chat.ChatAsync(Ask("Protect @Finance Example documents from public AI websites", finance), "c", default, true);
        var sent = llm.Payload.ToString();
        Assert.NotEmpty(sent);
        Assert.DoesNotContain("Finance Example", sent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("{group1}", sent);
        Assert.Contains("Finance Example", r.Message);               // the model said {group1}; the user sees the name
    }

    // ---- The Graph readers (fake Graph, read-only) ----

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext c, CancellationToken ct) => new("t", DateTimeOffset.UtcNow.AddHours(1));
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext c, CancellationToken ct) => new(GetToken(c, ct));
    }

    private sealed class FakeGraph(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Url)> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls.Add((r.Method, Uri.UnescapeDataString(r.RequestUri!.PathAndQuery)));
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static (GraphReader, FakeGraph) Reader(HttpStatusCode code, string body)
    {
        var fake = new FakeGraph(code, body);
        var http = new HttpClient(new ReadOnlyGuardHandler { InnerHandler = fake }) { BaseAddress = new Uri("https://graph.microsoft.com") };
        return (new GraphReader(http, new FakeCredential()), fake);
    }

    private const string SignInJson = """
        {"value":[
          {"createdDateTime":"2026-12-21T09:00:00Z","appDisplayName":"Microsoft Teams","ipAddress":"203.0.113.9","userPrincipalName":"alex.example@example.com",
           "location":{"city":"Pune"},"clientAppUsed":"Browser","conditionalAccessStatus":"failure",
           "status":{"errorCode":53000,"failureReason":"Device is not in required device state"},
           "deviceDetail":{"isCompliant":false,"isManaged":true},
           "appliedConditionalAccessPolicies":[{"displayName":"Require compliant device","result":"failure","enforcedGrantControls":["compliantDevice"]}]},
          {"createdDateTime":"2026-12-21T10:00:00Z","appDisplayName":"Microsoft Outlook","status":{"errorCode":0},"conditionalAccessStatus":"notApplied"}
        ]}
        """;

    [Fact]
    public async Task Graph_sign_in_reader_reads_with_GET_filters_by_user_and_time_and_drops_ip_location_and_name()
    {
        var (g, fake) = Reader(HttpStatusCode.OK, SignInJson);
        var from = new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);
        var res = await new GraphSignInReader(g).ReadAsync(DemoDirectory.AlexId.ToString(), from, from.AddDays(1), default);

        var call = Assert.Single(fake.Calls);
        Assert.Equal(HttpMethod.Get, call.Method);
        Assert.Contains($"userId eq '{DemoDirectory.AlexId}'", call.Url);
        Assert.Contains("createdDateTime ge 2026-12-21T00:00:00Z", call.Url);
        Assert.Equal(2, res.Events.Count);
        var failed = res.Events.Single(e => !e.Succeeded);
        Assert.Equal(53000, failed.ErrorCode);
        Assert.Equal("failure", failed.Policies!.Single().Result);
        Assert.Contains("compliantDevice", failed.Policies!.Single().GrantControls);
        var dump = JsonSerializer.Serialize(res);
        foreach (var leak in new[] { "203.0.113.9", "Pune", "alex.example@example.com" }) Assert.DoesNotContain(leak, dump);
        Assert.Contains(res.Limits, l => l.Contains("did not include which Conditional Access"));   // the Outlook row had no policy list
    }

    [Fact]
    public async Task Graph_sign_in_reader_maps_403_to_the_missing_permission()
    {
        var (g, _) = Reader(HttpStatusCode.Forbidden, """{"error":{"message":"secret tenant detail"}}""");
        var res = await new GraphSignInReader(g).ReadAsync(DemoDirectory.AlexId.ToString(), Now.AddDays(-1), Now, default);
        Assert.Contains("AuditLog.Read.All", res.MissingPermissions);
        Assert.False(res.Failed);
        Assert.DoesNotContain("secret tenant detail", JsonSerializer.Serialize(res));
    }

    [Fact]
    public async Task Graph_sign_in_reader_refuses_a_user_id_that_is_not_a_guid()
    {
        var (g, fake) = Reader(HttpStatusCode.OK, "{}");
        await Assert.ThrowsAsync<ArgumentException>(() => new GraphSignInReader(g).ReadAsync("x' or true --", Now.AddDays(-1), Now, default));
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task Graph_directory_lookup_escapes_quotes_and_returns_at_most_names()
    {
        var (g, fake) = Reader(HttpStatusCode.OK, """{"value":[{"id":"11111111-1111-4111-8111-111111111111","displayName":"Aoife O'Brien","userPrincipalName":"aoife@example.com"}]}""");
        var res = await new GraphDirectoryLookup(g).SearchAsync("user", "O'Brien", default);
        Assert.Contains("startswith(displayName,'O''Brien')", fake.Calls.Single().Url);
        Assert.Equal("Aoife O'Brien", res.Items.Single().Label);
        var (g2, _) = Reader(HttpStatusCode.Forbidden, "{}");
        Assert.Contains("User.Read.All", (await new GraphDirectoryLookup(g2).SearchAsync("user", "alex", default)).MissingPermissions);
    }
}
