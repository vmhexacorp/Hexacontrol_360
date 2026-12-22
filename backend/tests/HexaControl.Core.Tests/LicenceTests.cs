using System.Text.Json;
using HexaControl.Connectors;
using HexaControl.Connectors.Graph;
using HexaControl.Core;
using HexaControl.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace HexaControl.Core.Tests;

/// <summary>Phase 3 of the Policy Advisor spec: licence lookup by group or user, and CSV export. Invented identities only (example.com).</summary>
public class LicenceTests
{
    private static readonly SeedData Seed = SeedLoader.Load(FindSeed());
    private static readonly AdvisorEngine Engine = new(Seed.Catalogue);
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static string FindSeed()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "data", "seed"))) d = d.Parent;
        return Path.Combine(d!.FullName, "data", "seed");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Audit : IAuditStore
    {
        public readonly List<AuditEvent> Events = [];
        public void Append(AuditEvent e) => Events.Add(e);
        public IReadOnlyList<AuditEvent> List() => Events;
        public void ClearForDemoReset() => Events.Clear();
    }

    private sealed class CountingLlm : IAdvisorLlm
    {
        public int Calls;
        public Task<LlmSelection> SelectAsync(LlmPrompt p, CancellationToken ct) { Calls++; throw new HttpRequestException("must not be called"); }
        public Task<LlmNarration> NarrateAsync(NarrationPrompt p, CancellationToken ct) { Calls++; throw new HttpRequestException("must not be called"); }
    }

    private sealed class FixedLicences(LicenceSnapshot snap) : ILicenceReader
    {
        public int Calls;
        public Task<LicenceSnapshot> ReadGroupAsync(string groupId, CancellationToken ct) { Calls++; return Task.FromResult(snap); }
        public Task<LicenceSnapshot> ReadUserAsync(string userId, CancellationToken ct) { Calls++; return Task.FromResult(snap); }
    }

    private static (AdvisorChatService Chat, Audit Audit, AnswerStore Store, CountingLlm Llm, Clock Clock) Build(ILicenceReader reader, bool flag = true)
    {
        var audit = new Audit(); var clock = new Clock(Now);
        var store = new AnswerStore(clock); var llm = new CountingLlm();
        var demo = new DemoService(Seed, Engine, audit, clock);
        var chat = new AdvisorChatService(demo, new AdvisorLlmOptions { Mode = AdvisorLlmModes.LlmWithFallback }, clock, NullLogger<AdvisorChatService>.Instance,
            llm, null, new AdvisorFeatureOptions { UserLevelEvidence = flag }, null, new LicenceService(reader, audit, store, clock));
        return (chat, audit, store, llm, clock);
    }

    private static readonly PickedEntity Finance = new("group", DemoDirectory.FinanceId.ToString(), "Finance Example");
    private static readonly PickedEntity Alex = new("user", DemoDirectory.AlexId.ToString(), "Alex Example");
    private static readonly PickedEntity Priya = new("user", DemoDirectory.PriyaId.ToString(), "Priya Example");

    private static ChatRequest Ask(string text, PickedEntity? who = null, AnswerContext? ctx = null, string? prev = null) =>
        new(text, null, null, null, who is null ? null : [who], "UTC", ctx, prev);

    private static string Metric(AdvisorAnswer a, string label) => a.Blocks.Single(b => b.Kind == "Metrics").Metrics!.Single(m => m.Label == label).Value;
    private static TableData Table(AdvisorAnswer a, string title) => a.Blocks.Single(b => b.Table is not null && b.Title == title).Table!;

    // ---- Acceptance test 2 ----

    [Fact]
    public async Task Which_licences_are_assigned_to_Finance_gives_counts_exceptions_and_an_export()
    {
        var (chat, audit, store, llm, _) = Build(new DemoLicenceReader());
        var r = await chat.ChatAsync(Ask("Which licences are assigned to @Finance Example?", Finance), "caller", default, true);
        var a = r.Answer!;

        Assert.Equal(RequestTypes.TenantQuery, a.RequestType);
        Assert.Equal(AnswerStatus.Answered, a.Status);
        Assert.Equal(Confidence.Confirmed, a.Confidence);
        Assert.Equal("7 of 8 people in this group have a licence. 2 need a look.", a.Headline);
        Assert.Equal("8", Metric(a, "People")); Assert.Equal("1", Metric(a, "No licence")); Assert.Equal("1", Metric(a, "Disabled with licence"));

        var bySku = Table(a, "Licences in use").Rows;
        Assert.Equal(["Microsoft 365 E5 (SPE_E5)", "5"], bySku[0]);
        Assert.Equal(["Microsoft 365 E3 (SPE_E3)", "2"], bySku[1]);
        var off = Table(a, "Parts of a licence that are turned off").Rows.Single();
        Assert.Equal(["Microsoft 365 E5 (SPE_E5)", "TEAMS1", "1"], off);

        var people = Table(a, "People (exceptions first)");
        Assert.Equal(8, people.Total); Assert.True(people.Pageable);
        Assert.Contains("No licence", people.Rows[0][5] + people.Rows[1][5]);          // exceptions come first
        Assert.Contains("disabled but still holds a licence", people.Rows[0][5] + people.Rows[1][5]);
        Assert.Contains(a.Unknowns, u => u.Contains("No rule was given"));             // E5 is never assumed

        Assert.Equal(0, llm.Calls);
        var export = Assert.Single(a.NextActions, n => n.Kind == "export");
        Assert.Equal(a.ExportId, export.Value);
        Assert.Equal(8, store.Get("caller", a.ExportId!)!.Rows.Count);

        var ev = Assert.Single(audit.Events);
        Assert.Equal("lookup", ev.Decision); Assert.Equal("rows=8", ev.Comment);
        var dump = JsonSerializer.Serialize(audit.Events);
        Assert.DoesNotContain("Finance", dump); Assert.DoesNotContain(DemoDirectory.FinanceId.ToString(), dump); Assert.DoesNotContain("example.com", dump);
    }

    [Fact]
    public async Task A_named_licence_finds_people_who_have_a_licence_but_not_that_one()
    {
        var (chat, _, _, _, _) = Build(new DemoLicenceReader());
        var a = (await chat.ChatAsync(Ask("Who in @Finance Example is missing E5?", Finance), "c", default, true)).Answer!;
        Assert.Equal("2", Metric(a, "Licensed but not E5"));
        var rows = Table(a, "People (exceptions first)").Rows;
        Assert.Equal(4, rows.Count(r => r[5].Length > 0));
        Assert.Contains(rows, r => r[5].Contains("Has a licence but not E5"));
        Assert.Equal("E5", a.Context.Rule);
        Assert.DoesNotContain(a.Unknowns, u => u.Contains("No rule was given"));
    }

    [Fact]
    public async Task A_missing_licence_question_without_a_rule_asks_which_licence_and_offers_the_ones_in_use()
    {
        var (chat, _, _, _, _) = Build(new DemoLicenceReader());
        var a = (await chat.ChatAsync(Ask("Which licences are missing in @Finance Example?", Finance), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.NeedsClarification, a.Status);
        Assert.Equal("Which licence should everyone in this group have?", a.Headline);
        Assert.Equal(["Who is missing E5?", "Who is missing E3?"], a.NextActions.Select(n => n.Value));
    }

    [Fact]
    public async Task A_follow_up_about_the_same_group_is_still_a_licence_question()
    {
        var (chat, _, _, _, _) = Build(new DemoLicenceReader());
        var first = (await chat.ChatAsync(Ask("Which licences are assigned to @Finance Example?", Finance), "c", default, true)).Answer!;
        var follow = (await chat.ChatAsync(Ask("Which of them are missing E5?", Finance, first.Context, first.RequestType), "c", default, true)).Answer!;
        Assert.Equal(RequestTypes.TenantQuery, follow.RequestType);
        Assert.Equal("2", Metric(follow, "Licensed but not E5"));
    }

    [Fact]
    public async Task One_person_is_described_in_a_sentence()
    {
        var (chat, _, _, _, _) = Build(new DemoLicenceReader());
        var alex = (await chat.ChatAsync(Ask("Which licences does @Alex Example have?", Alex), "c", default, true)).Answer!;
        Assert.Equal("This person holds 1 licence: Microsoft 365 E5 (SPE_E5).", alex.Headline);
        var priya = (await chat.ChatAsync(Ask("Which licences does @Priya Example have?", Priya), "c", default, true)).Answer!;
        Assert.Equal("This person has no licence assigned.", priya.Headline);
    }

    [Fact]
    public async Task Without_a_picked_group_it_asks_and_reads_nothing()
    {
        var reader = new FixedLicences(new LicenceSnapshot([], [], [], [], false, false));
        var (chat, audit, _, llm, _) = Build(reader);
        var a = (await chat.ChatAsync(Ask("Which licences are assigned to Finance?"), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.NeedsClarification, a.Status);
        Assert.Contains("Type @", a.Headline);
        Assert.Equal(0, reader.Calls); Assert.Equal(0, llm.Calls); Assert.Empty(audit.Events);
    }

    // ---- Permissions and limits (acceptance test 8) ----

    [Fact]
    public async Task A_refused_permission_is_missing_access_not_an_empty_group()
    {
        var denied = new LicenceSnapshot([], [], ["GroupMember.Read.All", "User.Read.All"], ["Only user accounts are listed."], false, false);
        var (chat, audit, _, _, _) = Build(new FixedLicences(denied));
        var a = (await chat.ChatAsync(Ask("Which licences are assigned to @Finance Example?", Finance), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.Partial, a.Status);
        Assert.Contains("GroupMember.Read.All", a.Headline);
        Assert.DoesNotContain("No people were found", a.Headline);
        Assert.Contains("GroupMember.Read.All", a.Evidence.Single().MissingPermissions);
        Assert.Null(a.ExportId);
        Assert.Equal("partial", Assert.Single(audit.Events).Outcome);
    }

    [Fact]
    public async Task Unreadable_licence_names_fall_back_to_short_ids_and_say_so()
    {
        var members = new[] { new LicenceMember("A Example", "a@example.com", true, [new AssignedSku("aaaaaaaa-1111-4111-8111-111111111111", [])]) };
        var snap = new LicenceSnapshot(members, [], ["Organization.Read.All"], [], false, false);
        var (chat, _, _, _, _) = Build(new FixedLicences(snap));
        var a = (await chat.ChatAsync(Ask("Which licences are assigned to @Finance Example?", Finance), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.Answered, a.Status);
        Assert.Equal("Unknown licence (aaaaaaaa)", Table(a, "Licences in use").Rows[0][0]);
        Assert.Contains(a.Unknowns, u => u.Contains("Organization.Read.All"));
    }

    [Fact]
    public async Task Large_groups_show_the_first_50_rows_with_the_total_and_say_when_the_read_was_capped()
    {
        var sku = Guid.NewGuid().ToString();
        var members = Enumerable.Range(1, 120).Select(i => new LicenceMember($"User {i:000} Example", $"u{i}@example.com", true, [new AssignedSku(sku, [])])).ToList();
        var snap = new LicenceSnapshot(members, [new SkuInfo(sku, "SPE_E5", new Dictionary<string, string>())], [], [], true, false);
        var (chat, _, store, _, _) = Build(new FixedLicences(snap));
        var a = (await chat.ChatAsync(Ask("Which licences are assigned to @Finance Example?", Finance), "c", default, true)).Answer!;
        var people = Table(a, "People (exceptions first)");
        Assert.Equal(50, people.Rows.Count); Assert.Equal(120, people.Total);
        Assert.Equal(120, store.Get("c", a.ExportId!)!.Rows.Count);                 // the export has every row
        Assert.Contains(a.Unknowns, u => u.Contains("Only the first 120 people"));
    }

    // ---- Role and flag ----

    [Fact]
    public async Task Flag_off_and_Viewer_never_read_licences()
    {
        var reader = new FixedLicences(new LicenceSnapshot([], [], [], [], false, false));
        var a = (await Build(reader, flag: false).Chat.ChatAsync(Ask("Which licences are assigned to @Finance Example?", Finance), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.Unsupported, a.Status);
        await Assert.ThrowsAsync<UserLevelForbiddenException>(() => Build(reader).Chat.ChatAsync(Ask("Which licences are assigned to @Finance Example?", Finance), "c", default, false));
        Assert.Equal(0, reader.Calls);
    }

    // ---- Export store: only your own, expires, bounded ----

    [Fact]
    public void A_stored_table_is_only_for_its_owner_and_expires_after_30_minutes()
    {
        var clock = new Clock(Now); var store = new AnswerStore(clock);
        var id = store.Put("alice", new StoredTable("Licences", ["A"], [["1"]], Now));
        Assert.NotNull(store.Get("alice", id));
        Assert.Null(store.Get("bob", id));                                           // someone else's: looks like "not found"
        clock.Now = Now.AddMinutes(29); Assert.NotNull(store.Get("alice", id));
        clock.Now = Now.AddMinutes(31); Assert.Null(store.Get("alice", id));
    }

    [Fact]
    public void Each_person_keeps_at_most_five_tables()
    {
        var clock = new Clock(Now); var store = new AnswerStore(clock);
        var ids = Enumerable.Range(0, 7).Select(i => { clock.Now = Now.AddSeconds(i); return store.Put("alice", new StoredTable("T", ["A"], [[i.ToString()]], Now)); }).ToList();
        Assert.Null(store.Get("alice", ids[0])); Assert.Null(store.Get("alice", ids[1]));
        Assert.NotNull(store.Get("alice", ids[6]));
    }

    // ---- CSV (acceptance test 11) ----

    [Fact]
    public void The_csv_neutralises_formulas_in_names_and_quotes_commas()
    {
        var csv = CsvSafe.Document(["Name", "Note"], [["=HYPERLINK(\"http://x\")", "a,b"], ["+cmd|' /C calc'!A0", "@SUM(1)"], ["Plain", "ok"]]);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Name,Note", lines[0]);
        Assert.StartsWith("\"'=HYPERLINK", lines[1]);
        Assert.Contains("\"a,b\"", lines[1]);
        Assert.StartsWith("'+cmd", lines[2]);
        Assert.EndsWith("'@SUM(1)", lines[2]);
        Assert.Equal("Plain,ok", lines[3]);
    }

    // ---- The Graph reader (fake Graph, read-only) ----

    [Fact]
    public async Task Graph_reader_reads_group_members_and_skus_with_GET_only_and_maps_disabled_plans()
    {
        var calls = new List<string>();
        var http = new HttpClient(new ReadOnlyGuardHandler { InnerHandler = new Route(calls) }) { BaseAddress = new Uri("https://graph.microsoft.com") };
        var reader = new GraphLicenceReader(new GraphReader(http, new Cred()));
        var snap = await reader.ReadGroupAsync(DemoDirectory.FinanceId.ToString(), default);

        Assert.All(calls, c => Assert.StartsWith("GET ", c));
        Assert.Contains(calls, c => c.Contains($"/v1.0/groups/{DemoDirectory.FinanceId}/transitiveMembers/microsoft.graph.user"));
        Assert.Contains(calls, c => c.Contains("/v1.0/subscribedSkus"));
        Assert.Equal(2, snap.Members.Count);
        Assert.Equal("SPE_E5", snap.Skus.Single().PartNumber);
        Assert.Equal(["57ff2da0-773e-42df-b2af-ffb7a2317929"], snap.Members[0].Licences[0].DisabledPlans);
        Assert.False(snap.Members[1].AccountEnabled);
        Assert.Empty(snap.MissingPermissions);
    }

    [Fact]
    public async Task Graph_reader_maps_403_to_the_missing_permissions_and_refuses_a_bad_id()
    {
        var http = new HttpClient(new ReadOnlyGuardHandler { InnerHandler = new Route([], System.Net.HttpStatusCode.Forbidden) }) { BaseAddress = new Uri("https://graph.microsoft.com") };
        var reader = new GraphLicenceReader(new GraphReader(http, new Cred()));
        var snap = await reader.ReadGroupAsync(DemoDirectory.FinanceId.ToString(), default);
        Assert.Contains("GroupMember.Read.All", snap.MissingPermissions);
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadGroupAsync("x' or true", default));
    }

    private sealed class Cred : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext c, CancellationToken ct) => new("t", DateTimeOffset.UtcNow.AddHours(1));
        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext c, CancellationToken ct) => new(GetToken(c, ct));
    }

    private const string SkusJson = """
        {"value":[{"skuId":"06ebc4ee-1bb5-47dd-8120-11324bc54e06","skuPartNumber":"SPE_E5","servicePlans":[{"servicePlanId":"57ff2da0-773e-42df-b2af-ffb7a2317929","servicePlanName":"TEAMS1"}]}]}
        """;

    private const string MembersJson = """
        {"value":[
          {"id":"1","displayName":"A Example","userPrincipalName":"a@example.com","accountEnabled":true,"assignedLicenses":[{"skuId":"06ebc4ee-1bb5-47dd-8120-11324bc54e06","disabledPlans":["57ff2da0-773e-42df-b2af-ffb7a2317929"]}]},
          {"id":"2","displayName":"B Example","userPrincipalName":"b@example.com","accountEnabled":false,"assignedLicenses":[]}
        ]}
        """;

    private sealed class Route(List<string> calls, System.Net.HttpStatusCode code = System.Net.HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            calls.Add($"{r.Method} {Uri.UnescapeDataString(r.RequestUri!.PathAndQuery)}");
            var json = code != System.Net.HttpStatusCode.OK ? "{}" : r.RequestUri.AbsolutePath.EndsWith("/subscribedSkus") ? SkusJson : MembersJson;
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
