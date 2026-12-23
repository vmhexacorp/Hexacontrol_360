using System.Text.Json;
using HexaControl.Core;
using HexaControl.Infrastructure;

namespace HexaControl.Core.Tests;

/// <summary>ENG-002 Phase 3: follow-ups, Intune device correlation, change draft. Invented people at example.com.</summary>
public class SignInPhase3Tests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly Caller Me = new("oid-me", null, true, false);
    private static readonly Caller Other = new("oid-other", null, false, true);
    private static readonly SignInPlaybooks Pb = SignInPlaybookLoader.Load(FindSeed());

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

    private sealed class Rig
    {
        public readonly InvestigationOptions Opt;
        public readonly Audit Log = new();
        public readonly CaseStore Cases;
        public readonly FakeDeviceEvidenceSource Devices = new();
        public readonly SignInCaseService Svc;
        public Rig(bool deviceOn = true)
        {
            Opt = new() { Enabled = true, AllowedGroupIds = [FakeSignInSource.AllowedGroup], TenantId = "tenant-1", DeviceCorrelation = deviceOn };
            var clock = new Clock(Now);
            var src = FakeSignInSource.Standard(Now);
            Cases = new CaseStore(Opt, clock);
            Svc = new SignInCaseService(src, new SubjectScope(src, Opt), Cases, new InvestigationAudit(Log, Opt, clock), Opt, clock, Pb, Devices);
        }
        public Task<SignInCase> Search(string user) =>
            Svc.SearchAsync(Me, new(user, "2026-12-21", null, null, null, "UTC", null, null), default);
        public SignInCase Put(params SignInCaseEvent[] events)
        {
            var c = Case(events);
            Cases.Add(Me.Oid, c);
            return c;
        }
    }

    private static SignInCaseEvent Ev(string id, int code, string app = "Microsoft Teams", int minute = 0, string? device = "dev-1", IReadOnlyList<CaPolicyResult>? ca = null) =>
        new(id, new DateTimeOffset(2026, 12, 21, 5, minute, 0, TimeSpan.Zero), app, "Browser", null, id, SignInOutcome.For(code), code, code == 0 ? null : "Reason from Microsoft.", null, "failure", ca, "203.0.113.9", "Pune, IN", device, "ALEX-LAPTOP", null);

    private static SignInCase Case(params SignInCaseEvent[] events) =>
        new("0123456789abcdef01234567", "tenant-1", "a1e4c000-0000-4000-8000-000000000001", "Alex Example", new WindowUtc(Now.AddHours(-6), Now.AddHours(-5)), "UTC", null,
            events, [], EvidenceStatus.Complete, EvidenceStates.Ok, [], [], ["Only interactive sign-ins are included."], [], Now, "NOT_DEPLOYED", "Searching: Alex Example, 21 Dec, all apps", false);

    // ================= Follow-ups =================

    [Fact]
    public async Task What_happened_next_lists_later_sign_ins_and_says_a_missing_one_proves_nothing()
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Alex);
        var a = rig.Svc.FollowUp(Me, c.CaseId, new("next", "1001"));
        Assert.Contains("asked for more proof (error 50076)", a.Answer);
        Assert.Contains("Microsoft Teams: succeeded", a.Answer);
        Assert.Contains("Microsoft Outlook: succeeded", a.Answer);
        Assert.Equal(["1001", "1002", "1003", "1004"], a.EvidenceIds);

        var last = rig.Svc.FollowUp(Me, c.CaseId, new("next", "1004"));
        Assert.Contains("That does not show that none happened afterwards", last.Answer);
        Assert.Contains("Nothing new was read from the tenant", last.Limitations[0]);
        Assert.Contains("Only interactive sign-ins are included.", last.Limitations);
    }

    [Fact]
    public void Same_error_counts_the_repeats_and_other_apps_and_policies_describe_only_what_was_read()
    {
        var rig = new Rig();
        var comp = new CaPolicyResult("Require compliant device (example)", "failure", ["compliantDevice"], []);
        var c = rig.Put(Ev("1", 53000, minute: 1, ca: [comp]), Ev("2", 53000, minute: 5, ca: [comp]), Ev("3", 0, "Microsoft Outlook", 9, ca: null), Ev("4", 50126, minute: 12, ca: []));

        var same = rig.Svc.FollowUp(Me, c.CaseId, new("same-error", "1"));
        Assert.Contains("Error 53000 appears 2 times", same.Answer);
        Assert.Equal(["1", "2"], same.EvidenceIds);
        Assert.Contains("appears once", rig.Svc.FollowUp(Me, c.CaseId, new("same-error", "4")).Answer);
        Assert.Contains("succeeded, so there is no error to compare", rig.Svc.FollowUp(Me, c.CaseId, new("same-error", "3")).Answer);

        var apps = rig.Svc.FollowUp(Me, c.CaseId, new("other-apps", null));
        Assert.Contains("2 apps in this search", apps.Answer);
        Assert.Contains("Microsoft Teams: 0 succeeded, 3 failed", apps.Answer);

        var pol = rig.Svc.FollowUp(Me, c.CaseId, new("policies", null));
        Assert.Contains("\"Require compliant device (example)\" (failure) in 2 sign-ins", pol.Answer);
        Assert.Contains("returned no policy details for 1 of 4", pol.Answer);
    }

    [Fact]
    public void A_filtered_search_says_other_apps_were_not_read_and_an_empty_case_proves_nothing()
    {
        var rig = new Rig();
        var filtered = Case(Ev("1", 0)) with { AppFilter = "Teams" };
        rig.Cases.Add(Me.Oid, filtered);
        var a = rig.Svc.FollowUp(Me, filtered.CaseId, new("other-apps", null));
        Assert.Contains(a.Limitations, l => l.Contains("limited to Teams") && l.Contains("not read"));

        var empty = Case() with { CaseId = "fedcba9876543210fedcba98", State = EvidenceStates.NoEvents };
        rig.Cases.Add(Me.Oid, empty);
        Assert.Contains("does not show that nothing happened", rig.Svc.FollowUp(Me, empty.CaseId, new("policies", null)).Answer);
    }

    [Fact]
    public async Task Follow_up_rules_unknown_keys_missing_selection_foreign_cases_and_audit()
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Alex);
        Assert.Throws<ArgumentException>(() => rig.Svc.FollowUp(Me, c.CaseId, new("tell me everything", null)));
        Assert.Throws<ArgumentException>(() => rig.Svc.FollowUp(Me, c.CaseId, new(null, null)));
        Assert.Throws<ArgumentException>(() => rig.Svc.FollowUp(Me, c.CaseId, new("next", null)));                // needs a sign-in
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.FollowUp(Me, c.CaseId, new("next", "9999")));
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.FollowUp(Other, c.CaseId, new("policies", null)));
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.FollowUp(Me, "nope", new("policies", null)));
        Assert.DoesNotContain(rig.Log.Events, e => e.Action == "followup");

        rig.Svc.FollowUp(Me, c.CaseId, new("policies", null));
        var e = Assert.Single(rig.Log.Events, x => x.Action == "followup");
        Assert.Equal("policies", e.Outcome);
        Assert.DoesNotContain("example.com", JsonSerializer.Serialize(e));
        Assert.DoesNotContain("Alex", JsonSerializer.Serialize(e));
    }

    // ================= Device correlation =================

    [Fact]
    public async Task A_known_device_is_reported_with_its_state_and_the_53000_caveat_when_it_is_compliant_now()
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Alex);
        var d = await rig.Svc.DeviceAsync(Me, c.CaseId, "1001", default);
        Assert.Equal(DeviceStates.Ok, d.State);
        Assert.Equal(Certainty.Confirmed, d.Certainty);
        Assert.Equal("noncompliant", d.Device!.Compliance);
        Assert.Contains("not compliant now", d.Summary);
        Assert.Contains(d.Notes, n => n.Contains("may differ from the state at the time"));

        var ok = rig.Put(Ev("9", 53000, device: "dev-ok"));
        var okd = await rig.Svc.DeviceAsync(Me, ok.CaseId, "9", default);
        Assert.Contains("compliance may have changed since", okd.Summary);
    }

    [Theory]
    [InlineData(SourceState.NoPermission, EvidenceStates.NoPermission)]
    [InlineData(SourceState.Throttled, EvidenceStates.Throttled)]
    [InlineData(SourceState.ConnectorOff, EvidenceStates.ConnectorOff)]
    [InlineData(SourceState.Failed, EvidenceStates.Error)]
    public async Task Intune_problems_make_the_device_UNKNOWN_and_each_state_stays_apart(SourceState forced, string expected)   // test 8
    {
        var rig = new Rig();
        rig.Devices.ForceState = forced;
        var c = await rig.Search(FakeSignInSource.Alex);
        var d = await rig.Svc.DeviceAsync(Me, c.CaseId, "1001", default);
        Assert.Equal(expected, d.State);
        Assert.Equal(Certainty.Unknown, d.Certainty);
        Assert.Null(d.Device);
        Assert.Contains("unknown", d.Summary, StringComparison.OrdinalIgnoreCase);
        if (forced == SourceState.NoPermission) Assert.Contains("DeviceManagementManagedDevices.Read.All", d.MissingPermissions);
        // the rest of the case still works
        Assert.Equal(Certainty.Confirmed, rig.Svc.Analyze(Me, new(c.CaseId, ["1001"])).Certainty);
    }

    [Fact]
    public async Task With_the_switch_off_Intune_is_never_called()
    {
        var rig = new Rig(deviceOn: false);
        var c = await rig.Search(FakeSignInSource.Alex);
        var d = await rig.Svc.DeviceAsync(Me, c.CaseId, "1001", default);
        Assert.Equal(EvidenceStates.ConnectorOff, d.State);
        Assert.Equal(0, rig.Devices.Calls);
    }

    [Fact]
    public async Task No_device_not_found_and_duplicate_are_different_answers_and_other_peoples_cases_are_404()
    {
        var rig = new Rig();
        var c = rig.Put(Ev("1", 0, device: null), Ev("2", 0, device: "unknown-dev"), Ev("3", 0, device: "dev-dup"));
        Assert.Equal(DeviceStates.NoDevice, (await rig.Svc.DeviceAsync(Me, c.CaseId, "1", default)).State);
        Assert.Equal(DeviceStates.NotFound, (await rig.Svc.DeviceAsync(Me, c.CaseId, "2", default)).State);
        var dup = await rig.Svc.DeviceAsync(Me, c.CaseId, "3", default);
        Assert.Equal(DeviceStates.Ambiguous, dup.State);
        Assert.Null(dup.Device);
        Assert.Equal(2, rig.Devices.Calls);                                                                        // no device, no call

        await Assert.ThrowsAsync<CaseNotFoundException>(() => rig.Svc.DeviceAsync(Other, c.CaseId, "1", default));
        await Assert.ThrowsAsync<CaseNotFoundException>(() => rig.Svc.DeviceAsync(Me, c.CaseId, "99", default));
        var audit = JsonSerializer.Serialize(rig.Log.Events.Where(e => e.Action == "device"));
        Assert.Contains("\"Action\":\"device\"", audit);
        foreach (var leak in new[] { "dev-1", "ALEX", "example.com", "203.0.113" }) Assert.DoesNotContain(leak, audit);
    }

    [Fact]
    public async Task An_unrecognised_compliance_word_is_shown_as_written_and_not_interpreted()
    {
        var rig = new Rig();
        var src = new Odd();
        var svc = new SignInCaseService(FakeSignInSource.Standard(Now), new SubjectScope(FakeSignInSource.Standard(Now), rig.Opt), rig.Cases, new InvestigationAudit(rig.Log, rig.Opt, new Clock(Now)), rig.Opt, new Clock(Now), Pb, src);
        var c = rig.Put(Ev("1", 53000));
        var d = await svc.DeviceAsync(Me, c.CaseId, "1", default);
        Assert.Equal(Certainty.Unknown, d.Certainty);
        Assert.Contains("\"inGracePeriod\"", d.Summary);
        Assert.Contains("does not interpret it", d.Summary);
    }

    private sealed class Odd : IDeviceEvidenceSource
    {
        public Task<DeviceFetch> FindByEntraDeviceIdAsync(string id, CancellationToken ct) =>
            Task.FromResult(new DeviceFetch(SourceState.Ok, new DeviceInfo("inGracePeriod", null, null, null), false, []));
    }

    // ================= Change draft =================

    [Fact]
    public async Task A_change_draft_needs_a_diagnosis_names_no_person_and_is_marked_draft_and_recommendation_only()
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Alex);
        Assert.Throws<ArgumentException>(() => rig.Svc.ChangeDraft(Me, c.CaseId));                              // not analysed yet
        Assert.DoesNotContain(rig.Log.Events, e => e.Action == "change-draft");

        rig.Svc.Analyze(Me, new(c.CaseId, ["1001"]));
        var p = rig.Svc.ChangeDraft(Me, c.CaseId);
        Assert.Equal(SignInChangeDraft.ScenarioId, p.ScenarioId);
        Assert.True(p.DraftPendingSme);
        Assert.Equal("Recommendation only", p.Mode);
        Assert.Contains("Nothing was changed", p.Rollback);
        Assert.Contains(p.Prerequisites, x => x.StartsWith("Check: Check device compliance in Intune"));
        Assert.Contains(p.Conditions, x => x.StartsWith("CONFIRMED:"));
        var json = JsonSerializer.Serialize(p);
        foreach (var leak in new[] { "Alex", "example.com", "203.0.113", "Pune", "ALEX-LAPTOP", "a1e4c000" }) Assert.DoesNotContain(leak, json);

        Assert.Throws<CaseNotFoundException>(() => rig.Svc.ChangeDraft(Other, c.CaseId));
        var e = Assert.Single(rig.Log.Events, x => x.Action == "change-draft");
        Assert.Equal("draft", e.Outcome);
    }

    private static (ChangeRequestService Changes, Audit Log) Workflow(bool self = false)
    {
        var seed = SeedLoader.Load(FindSeed());
        var log = new Audit();
        var demo = new DemoService(seed, new AdvisorEngine(seed.Catalogue), log, new Clock(Now));
        return (new ChangeRequestService(demo, log, new InMemoryChangeRequestStore(), new ChangeRequestOptions { AllowSelfApproval = self }, new Clock(Now)), log);
    }

    [Fact]
    public async Task Submitting_goes_through_the_existing_workflow_pending_hashed_audited_and_decided_by_someone_else_with_no_production_change()   // test 9
    {
        var rig = new Rig();
        var (changes, log) = Workflow();
        var c = await rig.Search(FakeSignInSource.Alex);
        rig.Svc.Analyze(Me, new(c.CaseId, ["1001"]));
        var package = rig.Svc.ChangeDraft(Me, c.CaseId);

        var cr = changes.SubmitServerPackage(Me.Oid, "Mel Example", "please review", package);
        rig.Svc.RecordSubmitted(Me, c.CaseId, cr.Id);
        Assert.Equal(ChangeStatus.Pending, cr.Status);
        Assert.Equal(ChangeRequestService.HashOf(package), cr.PackageHash);
        Assert.Contains(log.Events, e => e.Decision == "submitted" && e.Comment == "please review");
        Assert.Equal("submitted " + cr.Id, rig.Log.Events.Last(e => e.Action == "change-draft").Outcome);
        Assert.Same(cr, changes.SubmitServerPackage(Me.Oid, "Mel Example", "again", package));                // a double click is the same request

        Assert.Throws<ChangeForbiddenException>(() => changes.Decide(Me.Oid, "Mel Example", cr.Id, new("approve", "ok")));   // separation of duties
        var done = changes.Decide(Other.Oid, "Pat Example", cr.Id, new("approve", "reviewed"));
        Assert.False(done.ProductionChange);
        Assert.Contains("No production change was made", done.Outcome);
    }

    [Fact]
    public void A_submission_with_a_control_character_or_a_long_note_is_refused_or_cleaned()
    {
        var (changes, _) = Workflow();
        var p = SignInChangeDraft.Build(Case(Ev("1", 53000)) with { Findings = [new CaseFinding("Device (CA)", Certainty.Confirmed, 1, ["1"], "x")] }, "v");
        Assert.Throws<ArgumentException>(() => changes.SubmitServerPackage("oid-a", "A", new string('n', 501), p));
        var ok = changes.SubmitServerPackage("oid-a", "A", "line\u0007break", p);
        Assert.Equal("line break", ok.Note);
    }
}
