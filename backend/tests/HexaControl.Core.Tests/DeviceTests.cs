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

/// <summary>Phase 4 of the Policy Advisor spec: Intune Windows compliance report with CSV. Invented identities only (example.com).</summary>
public class DeviceTests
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

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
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
    private sealed class Fixed(DeviceSnapshot snap) : IDeviceReader
    {
        public int Calls;
        public Task<DeviceSnapshot> ReadWindowsAsync(string? groupId, CancellationToken ct) { Calls++; return Task.FromResult(snap); }
    }

    private static (AdvisorChatService Chat, Audit Audit, AnswerStore Store, CountingLlm Llm) Build(IDeviceReader reader, bool flag = true)
    {
        var audit = new Audit(); var clock = new Clock(Now); var store = new AnswerStore(clock); var llm = new CountingLlm();
        var demo = new DemoService(Seed, Engine, audit, clock);
        var chat = new AdvisorChatService(demo, new AdvisorLlmOptions { Mode = AdvisorLlmModes.LlmWithFallback }, clock, NullLogger<AdvisorChatService>.Instance,
            llm, null, new AdvisorFeatureOptions { UserLevelEvidence = flag }, null, null, new DeviceService(reader, audit, store, clock));
        return (chat, audit, store, llm);
    }

    private static readonly PickedEntity Finance = new("group", DemoDirectory.FinanceId.ToString(), "Finance Example");
    private static readonly PickedEntity Other = new("group", Guid.NewGuid().ToString(), "Nobody Example");
    private static ChatRequest Ask(string text, PickedEntity? who = null, AnswerContext? ctx = null, string? prev = null) =>
        new(text, null, null, null, who is null ? null : [who], "UTC", ctx, prev);
    private static string Metric(AdvisorAnswer a, string label) => a.Blocks.Single(b => b.Kind == "Metrics").Metrics!.Single(m => m.Label == label).Value;
    private static TableData Table(AdvisorAnswer a, string titleStart) => a.Blocks.Single(b => b.Table is not null && b.Title!.StartsWith(titleStart)).Table!;

    [Theory]
    [InlineData("Generate Windows Intune compliance report", true)]
    [InlineData("How many devices are non-compliant?", true)]
    [InlineData("Which laptops have not synced?", true)]
    [InlineData("Which licences are assigned to Finance?", false)]
    [InlineData("Block example.com", false)]
    public void Device_questions_are_recognised(string text, bool expected) => Assert.Equal(expected, DeviceService.IsDeviceQuestion(text));

    // ---- Acceptance test 3 ----

    [Fact]
    public async Task The_Windows_compliance_report_has_totals_that_add_up_status_last_sync_and_a_download()
    {
        var (chat, audit, store, llm) = Build(new DemoDeviceReader(new Clock(Now)));
        var r = await chat.ChatAsync(Ask("Generate Windows Intune compliance report"), "caller", default, true);
        var a = r.Answer!;

        Assert.Equal(RequestTypes.Report, a.RequestType);
        Assert.Equal(AnswerStatus.Answered, a.Status);
        Assert.Equal(Confidence.Confirmed, a.Confidence);
        Assert.Equal("12 Windows devices: 8 compliant, 2 not compliant, 2 in other states. 2 have not synced in over 30 days.", a.Headline);

        int N(string l) => int.Parse(Metric(a, l));
        Assert.Equal(N("Devices"), N("Compliant") + N("Not compliant") + N("Other or unknown"));      // totals equal the sum of the states
        Assert.Equal(2, N("No sync for 30+ days"));

        var other = Table(a, "Other states").Rows;                                                      // the raw states are listed, not hidden
        Assert.Contains(other, x => x[0] == "inGracePeriod" && x[1] == "1");
        Assert.Contains(other, x => x[0] == "unknown" && x[1] == "1");

        var devices = Table(a, "Devices");
        Assert.True(devices.Pageable); Assert.Equal(12, devices.Total);
        Assert.Equal(["Device", "Primary user", "Compliance", "OS version", "Last sync (UTC)", "Days since sync"], devices.Columns);
        Assert.Equal("LAPTOP-EXAMPLE-09", devices.Rows[0][0]);                                          // not compliant first
        Assert.Equal("LAPTOP-EXAMPLE-10", devices.Rows[1][0]);
        Assert.Equal("Never", devices.Rows[1][4]);
        Assert.Equal("Not compliant", devices.Rows[0][2]);
        Assert.Contains(devices.Rows, x => x[0] == "LAPTOP-EXAMPLE-07" && x[5] == "45");                // stale but compliant
        Assert.Contains(devices.Rows, x => x[2] == "Other: inGracePeriod");

        var ev = Assert.Single(a.Evidence);
        Assert.Equal("All Windows devices managed by Intune", ev.Scope);
        Assert.Contains(ev.Limits, l => l.Contains("CSV only"));
        Assert.Equal(0, llm.Calls);
        Assert.Equal(12, store.Get("caller", a.ExportId!)!.Rows.Count);
        Assert.Equal("Windows compliance", store.Get("caller", a.ExportId!)!.Title);

        var e = Assert.Single(audit.Events);
        Assert.Equal("lookup", e.Decision); Assert.Equal("rows=12", e.Comment);
        var dump = JsonSerializer.Serialize(audit.Events);
        Assert.DoesNotContain("LAPTOP", dump); Assert.DoesNotContain("example.com", dump);
    }

    [Fact]
    public async Task Filters_change_the_rows_and_the_export_but_not_the_totals()
    {
        var (chat, _, store, _) = Build(new DemoDeviceReader(new Clock(Now)));
        var first = (await chat.ChatAsync(Ask("Generate Windows Intune compliance report"), "c", default, true)).Answer!;

        var nc = (await chat.ChatAsync(Ask("Show only non-compliant devices", null, first.Context, first.RequestType), "c", default, true)).Answer!;
        Assert.Equal("noncompliant", nc.Context.Filter);
        Assert.Equal("12", Metric(nc, "Devices"));                                                      // the summary still covers every device
        Assert.Equal(2, Table(nc, "Devices").Total);
        Assert.Contains("Showing only the 2 not compliant", nc.Headline);
        Assert.Equal(2, store.Get("c", nc.ExportId!)!.Rows.Count);                                      // the file matches what is on screen
        Assert.Contains(nc.NextActions, n => n.Label == "Show all devices");

        var stale = (await chat.ChatAsync(Ask("Show only stale devices", null, nc.Context, nc.RequestType), "c", default, true)).Answer!;
        Assert.Equal("stale", stale.Context.Filter);
        Assert.Equal(2, Table(stale, "Devices").Total);
        Assert.Contains("LAPTOP-EXAMPLE-07", store.Get("c", stale.ExportId!)!.Rows.Select(x => x[0]));

        var all = (await chat.ChatAsync(Ask("Show all devices", null, stale.Context, stale.RequestType), "c", default, true)).Answer!;
        Assert.Equal("", all.Context.Filter);
        Assert.Equal(12, Table(all, "Devices").Total);
    }

    [Fact]
    public async Task A_group_limits_the_report_to_the_devices_of_its_people()
    {
        var (chat, _, _, _) = Build(new DemoDeviceReader(new Clock(Now)));
        var a = (await chat.ChatAsync(Ask("Windows compliance report for @Finance Example", Finance), "c", default, true)).Answer!;
        Assert.Equal("5", Metric(a, "Devices")); Assert.Equal("3", Metric(a, "Compliant"));
        Assert.Equal("1", Metric(a, "Not compliant")); Assert.Equal("1", Metric(a, "Other or unknown")); Assert.Equal("1", Metric(a, "No sync for 30+ days"));
        Assert.Equal("Windows devices of people in 1 group", a.Evidence.Single().Scope);
        Assert.Contains(a.Unknowns, u => u.Contains("primary user"));

        var none = (await chat.ChatAsync(Ask("Windows compliance report for @Nobody Example", Other), "c", default, true)).Answer!;
        Assert.Equal("No Windows devices were found for this scope.", none.Headline);
        Assert.DoesNotContain(none.Blocks, b => b.Table is not null);
    }

    [Fact]
    public async Task A_refused_permission_is_missing_access_not_zero_devices()
    {
        var denied = new DeviceSnapshot([], ["DeviceManagementManagedDevices.Read.All"], ["Reading devices also needs an Intune licence."], false, false);
        var (chat, audit, _, _) = Build(new Fixed(denied));
        var a = (await chat.ChatAsync(Ask("Generate Windows Intune compliance report"), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.Partial, a.Status);
        Assert.Contains("DeviceManagementManagedDevices.Read.All", a.Headline);
        Assert.DoesNotContain("No Windows devices", a.Headline);
        Assert.Contains("DeviceManagementManagedDevices.Read.All", a.Evidence.Single().MissingPermissions);
        Assert.Null(a.ExportId);
        Assert.Equal("partial", Assert.Single(audit.Events).Outcome);

        var failed = new DeviceSnapshot([], [], [], false, true);
        Assert.Equal(AnswerStatus.Error, (await Build(new Fixed(failed)).Chat.ChatAsync(Ask("Generate Windows Intune compliance report"), "c", default, true)).Answer!.Status);
    }

    [Fact]
    public async Task Flag_off_and_Viewer_never_read_devices()
    {
        var reader = new Fixed(new DeviceSnapshot([], [], [], false, false));
        var off = (await Build(reader, flag: false).Chat.ChatAsync(Ask("Generate Windows Intune compliance report"), "c", default, true)).Answer!;
        Assert.Equal(AnswerStatus.Unsupported, off.Status);
        await Assert.ThrowsAsync<UserLevelForbiddenException>(() => Build(reader).Chat.ChatAsync(Ask("Generate Windows Intune compliance report"), "c", default, false));
        Assert.Equal(0, reader.Calls);
    }

    [Fact]
    public async Task Unusual_states_and_hostile_names_are_shown_as_text_and_neutralised_in_the_file()
    {
        var snap = new DeviceSnapshot(
        [
            new("=cmd|' /C calc'!A0", "evil@example.com", "configManager", "10.0.1", Now.AddDays(-1)),
            new("PC-02", "", "", "10.0.2", Now.AddDays(-1)),
        ], [], [], false, false);
        var (chat, _, store, _) = Build(new Fixed(snap));
        var a = (await chat.ChatAsync(Ask("Generate Windows Intune compliance report"), "c", default, true)).Answer!;
        Assert.Equal("2", Metric(a, "Other or unknown"));
        Assert.Contains(Table(a, "Other states").Rows, x => x[0] == "configManager");
        Assert.Contains(Table(a, "Other states").Rows, x => x[0] == "unknown");
        var t = store.Get("c", a.ExportId!)!;
        var csv = CsvSafe.Document(t.Columns, t.Rows);
        Assert.Contains("'=cmd", csv);                                                                // the formula is neutralised
        Assert.DoesNotContain("\n=cmd", csv);
    }

    // ---- The Graph reader (fake Graph, read-only) ----

    private sealed class Cred : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext c, CancellationToken ct) => new("t", DateTimeOffset.UtcNow.AddHours(1));
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext c, CancellationToken ct) => new(GetToken(c, ct));
    }

    private const string DevicesJson = """
        {"value":[
          {"id":"1","deviceName":"PC-A","userId":"aaaaaaaa-0000-4000-8000-000000000001","userPrincipalName":"a@example.com","osVersion":"10.0.26100","complianceState":"compliant","lastSyncDateTime":"2026-12-21T08:00:00Z"},
          {"id":"2","deviceName":"PC-B","userId":"bbbbbbbb-0000-4000-8000-000000000002","userPrincipalName":"b@example.com","osVersion":"10.0.19045","complianceState":"noncompliant","lastSyncDateTime":"0001-01-01T00:00:00Z"}
        ]}
        """;
    private const string MembersJson = """{"value":[{"id":"aaaaaaaa-0000-4000-8000-000000000001"}]}""";

    private sealed class Route(List<string> calls, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            calls.Add($"{r.Method} {Uri.UnescapeDataString(r.RequestUri!.PathAndQuery)}");
            var json = code != HttpStatusCode.OK ? "{}" : r.RequestUri.AbsolutePath.Contains("transitiveMembers") ? MembersJson : DevicesJson;
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private static (GraphDeviceReader, List<string>) Reader(HttpStatusCode code = HttpStatusCode.OK)
    {
        var calls = new List<string>();
        var http = new HttpClient(new ReadOnlyGuardHandler { InnerHandler = new Route(calls, code) }) { BaseAddress = new Uri("https://graph.microsoft.com") };
        return (new GraphDeviceReader(new GraphReader(http, new Cred())), calls);
    }

    [Fact]
    public async Task Graph_reader_reads_Windows_devices_with_a_fixed_filter_and_treats_year_1_as_never_synced()
    {
        var (reader, calls) = Reader();
        var snap = await reader.ReadWindowsAsync(null, default);
        var call = Assert.Single(calls);
        Assert.StartsWith("GET /v1.0/deviceManagement/managedDevices?$filter=operatingSystem eq 'Windows'", call);
        Assert.Equal(2, snap.Devices.Count);
        Assert.Null(snap.Devices[1].LastSync);
        Assert.Equal("noncompliant", snap.Devices[1].State);
        Assert.Equal("a@example.com", snap.Devices[0].PrimaryUser);
    }

    [Fact]
    public async Task Graph_reader_keeps_only_devices_of_group_members_and_rejects_a_bad_group_id()
    {
        var (reader, calls) = Reader();
        var snap = await reader.ReadWindowsAsync(DemoDirectory.FinanceId.ToString(), default);
        Assert.Equal(["PC-A"], snap.Devices.Select(d => d.Name));
        Assert.All(calls, c => Assert.StartsWith("GET ", c));
        Assert.Contains(calls, c => c.Contains($"/v1.0/groups/{DemoDirectory.FinanceId}/transitiveMembers/microsoft.graph.user"));
        await Assert.ThrowsAsync<ArgumentException>(() => reader.ReadWindowsAsync("x' or true", default));
    }

    [Fact]
    public async Task Graph_reader_maps_403_to_the_missing_permission()
    {
        var snap = await Reader(HttpStatusCode.Forbidden).Item1.ReadWindowsAsync(null, default);
        Assert.Contains("DeviceManagementManagedDevices.Read.All", snap.MissingPermissions);
        Assert.False(snap.Failed);
        var group = await Reader(HttpStatusCode.Forbidden).Item1.ReadWindowsAsync(DemoDirectory.FinanceId.ToString(), default);
        Assert.Contains("GroupMember.Read.All", group.MissingPermissions);
    }
}
