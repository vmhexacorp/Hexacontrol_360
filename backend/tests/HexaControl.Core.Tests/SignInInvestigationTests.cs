using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Core;
using HexaControl.Connectors;
using HexaControl.Connectors.Graph;
using HexaControl.Core;
using HexaControl.Infrastructure;

namespace HexaControl.Core.Tests;

/// <summary>
/// ENG-002 Phase 1: access control, audit, user lookup, search, timeline and event evidence.
/// Fake people only (example.com). No tenant is read. The numbers in the comments are the tests in section 11 of the spec.
/// </summary>
public class SignInInvestigationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly Caller Consultant = new("oid-consultant", null, true, false);
    private static readonly Caller Admin = new("oid-admin", null, false, true);
    private static readonly Caller Viewer = new("oid-viewer", null, false, false);

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingAudit : IAuditStore
    {
        public readonly List<AuditEvent> Events = [];
        public void Append(AuditEvent e) => Events.Add(e);
        public IReadOnlyList<AuditEvent> List() => Events;
        public void ClearForDemoReset() => Events.Clear();
    }

    private sealed class Rig
    {
        public readonly InvestigationOptions Opt = new() { Enabled = true, AllowedGroupIds = [FakeSignInSource.AllowedGroup], TenantId = "tenant-1" };
        public readonly FakeSignInSource Src;
        public readonly RecordingAudit Audit = new();
        public readonly MutableClock Clock = new(Now);
        public readonly SignInCaseService Svc;
        public readonly InvestigationAccess Access;
        public readonly CaseStore Cases;

        public Rig(Action<InvestigationOptions>? cfg = null)
        {
            cfg?.Invoke(Opt);
            Src = FakeSignInSource.Standard(Now);
            var audit = new InvestigationAudit(Audit, Opt, Clock);
            Access = new InvestigationAccess(Opt, audit);
            Cases = new CaseStore(Opt, Clock);
            Svc = new SignInCaseService(Src, new SubjectScope(Src, Opt), Cases, audit, Opt, Clock);
        }
    }

    // 21 Dec 10:00-11:00 in Kolkata is 04:30-05:30 UTC.
    private static SignInSearchRequest Req(string user, string? app = "teams", string? time = "10:30", string? date = "2026-12-21", string? tz = "Asia/Kolkata",
        int? half = null, string? corr = null, string? endDate = null) => new(user, date, endDate, time, half, tz, app, corr);

    private static string Dump(params object[] items) => string.Join("\n", items.Select(i => JsonSerializer.Serialize(i)));

    // ================= Access control and audit come first =================

    [Fact]
    public async Task The_feature_is_off_by_default_and_nothing_is_read_or_audited_while_off()
    {
        Assert.False(new InvestigationOptions().Enabled);
        var rig = new Rig(o => o.Enabled = false);
        Assert.Equal(AccessDecision.NotEnabled, rig.Access.Check(Consultant));
        Assert.Equal(AccessDecision.NotEnabled, rig.Access.Check(Viewer));
        Assert.Empty(rig.Audit.Events);
        Assert.Equal(0, rig.Src.Calls);
        await Task.CompletedTask;
    }

    [Fact]
    public void A_viewer_is_denied_and_the_denial_is_audited_without_detail()   // test 7 (role)
    {
        var rig = new Rig();
        Assert.Equal(AccessDecision.RoleDenied, rig.Access.Check(Viewer));
        Assert.Equal(AccessDecision.Allowed, rig.Access.Check(Consultant));
        Assert.Equal(AccessDecision.Allowed, rig.Access.Check(Admin));
        var e = Assert.Single(rig.Audit.Events);
        Assert.Equal("denied", e.Action);
        Assert.Equal("oid-viewer", e.UserObjectId);
        Assert.Null(e.SubjectObjectId);
    }

    [Fact]
    public void A_token_from_another_tenant_is_refused_and_a_missing_claim_is_refused_with_real_tokens()   // test 7 (other tenant)
    {
        var rig = new Rig(o => o.RequireTenantClaim = true);
        Assert.Equal(AccessDecision.TenantDenied, rig.Access.Check(Consultant with { TenantId = "tenant-2" }));
        Assert.Equal(AccessDecision.TenantDenied, rig.Access.Check(Consultant));                        // no tid claim
        Assert.Equal(AccessDecision.Allowed, rig.Access.Check(Consultant with { TenantId = "TENANT-1" }));
        Assert.Equal(2, rig.Audit.Events.Count(e => e.Action == "denied"));

        var dev = new Rig();                                                                              // dev tokens have no tenant claim
        Assert.Equal(AccessDecision.Allowed, dev.Access.Check(Consultant));
        Assert.Equal(AccessDecision.TenantDenied, dev.Access.Check(Consultant with { TenantId = "tenant-2" }));   // but a wrong one is still refused

        var unconfigured = new Rig(o => { o.RequireTenantClaim = true; o.TenantId = null; });
        Assert.Equal(AccessDecision.TenantDenied, unconfigured.Access.Check(Consultant with { TenantId = "tenant-1" }));   // fail closed
    }

    [Fact]
    public async Task The_audit_holds_the_spec_fields_and_nothing_personal()   // test 12 (audit)
    {
        var rig = new Rig();
        await rig.Svc.LookupAsync(Consultant, new("alex"), default);
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex), default);
        rig.Svc.View(Consultant, c.CaseId, c.Events[0].Id);

        Assert.Equal(["lookup", "search", "view"], rig.Audit.Events.Select(e => e.Action));
        var search = rig.Audit.Events.Single(e => e.Action == "search");
        Assert.Equal("oid-consultant", search.UserObjectId);
        Assert.Equal(FakeSignInSource.Alex, search.SubjectObjectId);
        Assert.Equal("tenant-1", search.TenantId);
        Assert.Equal(c.CaseId, search.CaseId);
        Assert.Equal("2026-12-21T04:30:00Z/2026-12-21T05:30:00Z", search.Window);
        Assert.Equal(3, search.ResultCount);
        Assert.Equal("", search.UserDisplayName);
        Assert.Equal(2, rig.Audit.Events.Count(e => e.Decision == InvestigationAudit.Decision && e.Action != "lookup"));

        var dump = Dump(rig.Audit.Events.Cast<object>().ToArray());
        foreach (var leak in new[] { "example.com", "Alex", "alex", "203.0.113", "Pune", "Device is not in required", "Require compliant", "ALEX-LAPTOP", "Teams" })
            Assert.DoesNotContain(leak, dump);
    }

    [Fact]
    public void New_audit_fields_extend_the_hash_chain_and_old_events_keep_their_hash()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hc-core-audit-{Guid.NewGuid():N}.jsonl");
        try
        {
            var old = new AuditEvent("e1", Now, "oid", "Name", "pkg", "approve", "", "ok");
            // The hash formula as it was before ENG-002: an event without the new fields must still produce the same value.
            var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
                string.Join('|', "GENESIS", old.Id, old.Utc.ToUniversalTime().ToString("O"), old.UserObjectId, old.UserDisplayName, old.PackageId, old.Decision, old.Comment, old.Outcome))));
            Assert.Equal(expected, AuditHash.Compute("GENESIS", old));

            var store = new JsonLinesAuditStore(path);
            store.Append(old);
            new InvestigationAudit(store, new InvestigationOptions { TenantId = "t" }, new MutableClock(Now))
                .Record("search", "oid-c", Guid.NewGuid().ToString(), "case1", new WindowUtc(Now.AddHours(-1), Now), 3, "ok");
            Assert.True(store.Verify().Ok);
            Assert.Equal(3, store.List()[1].ResultCount);

            File.WriteAllText(path, File.ReadAllText(path).Replace("\"resultCount\":3", "\"resultCount\":9"));
            Assert.False(store.Verify().Ok);                                                              // the new fields are protected too
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void An_unknown_audit_action_is_refused()
    {
        var a = new InvestigationAudit(new RecordingAudit(), new InvestigationOptions(), new MutableClock(Now));
        Assert.Throws<ArgumentException>(() => a.Record("delete", "oid", null, null, null, null, "ok"));
    }

    // ================= Scope =================

    [Fact]
    public async Task Nobody_can_be_searched_until_a_scope_is_set_and_AllUsers_must_be_chosen_on_purpose()
    {
        var none = new Rig(o => o.AllowedGroupIds = []);
        await Assert.ThrowsAsync<SubjectDeniedException>(() => none.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex), default));
        Assert.Equal(0, none.Src.SignInReads);

        var all = new Rig(o => { o.AllowedGroupIds = []; o.AllUsers = true; });
        var c = await all.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Morgan), default);
        Assert.Equal(EvidenceStates.Ok, c.State);
    }

    [Fact]
    public async Task An_out_of_scope_person_and_an_unknown_person_get_the_same_denial_with_no_detail()   // test 7 (scope, unknown)
    {
        var rig = new Rig();
        var a = await Assert.ThrowsAsync<SubjectDeniedException>(() => rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Morgan), default));
        var b = await Assert.ThrowsAsync<SubjectDeniedException>(() => rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Unknown), default));
        Assert.Equal(a.Message, b.Message);
        Assert.DoesNotContain("Morgan", a.Message);
        Assert.Equal(0, rig.Src.SignInReads);                                                              // no sign-in was read for either
        Assert.Equal(2, rig.Audit.Events.Count(e => e.Action == "denied" && e.Outcome == "scope"));
        Assert.DoesNotContain("example.com", Dump(rig.Audit.Events.Cast<object>().ToArray()));
    }

    // ================= Lookup =================

    [Fact]
    public async Task Lookup_returns_only_people_in_scope_and_hides_everyone_else()   // test 5 (several matches) and 7
    {
        var rig = new Rig();
        var alex = await rig.Svc.LookupAsync(Consultant, new("alex"), default);
        Assert.Equal(["Alex Example", "Alexis Example"], alex.Users.Select(u => u.DisplayName).Order());
        Assert.Equal(EvidenceStates.Ok, alex.State);

        var morgan = await rig.Svc.LookupAsync(Consultant, new("morgan"), default);
        var nobody = await rig.Svc.LookupAsync(Consultant, new("nobody"), default);
        Assert.Empty(morgan.Users);
        Assert.Equal(JsonSerializer.Serialize(morgan), JsonSerializer.Serialize(nobody));                  // out of scope looks like absent
    }

    [Theory]
    [InlineData("a;b"), InlineData("x"), InlineData("<script>alert(1)</script>")]
    public async Task Lookup_text_is_validated_before_anything_is_asked(string q)
    {
        var rig = new Rig();
        await Assert.ThrowsAsync<ArgumentException>(() => rig.Svc.LookupAsync(Consultant, new(q), default));
        Assert.Equal(0, rig.Src.Calls);
    }

    // ================= Search, timeline, event evidence =================

    [Fact]
    public async Task Search_returns_the_events_in_the_window_and_says_what_it_searched()   // test 1 (events), R7
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex), default);

        Assert.Equal("Searching: Alex Example, 21 Dec 10:00-11:00 Asia/Kolkata (04:30-05:30 UTC), app Teams", c.InterpretedScope);
        Assert.Equal(EvidenceStates.Ok, c.State);
        Assert.Equal(EvidenceStatus.Complete, c.EvidenceStatus);
        Assert.Equal(["1001", "1002", "1003"], c.Events.Select(e => e.Id));                                // Outlook (1004) is filtered out in code
        Assert.Equal(["failure", "interrupted", "success"], c.Events.Select(e => e.Outcome));              // test 3: the MFA prompt is not a failure
        Assert.Empty(c.SelectedSignInIds);                                                                 // several: the person picks
        Assert.Equal("NOT_DEPLOYED", c.ChangeStatus);
        Assert.Equal(c.WindowUtc.From, new DateTimeOffset(2026, 12, 21, 4, 30, 0, TimeSpan.Zero));
        Assert.Contains(c.Limitations, l => l.Contains("interactive", StringComparison.OrdinalIgnoreCase) && l.Contains("Non-interactive"));
        Assert.Contains(c.Limitations, l => l.Contains("3 of 4 sign-ins"));
    }

    [Fact]
    public async Task The_failed_event_shows_the_exact_policy_and_grant_control_and_lists_report_only_apart()   // test 1 (evidence), test 10 (shown separately)
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex), default);
        var v = rig.Svc.View(Consultant, c.CaseId, "1001");

        var applied = Assert.Single(v.Applied!);
        Assert.Equal("Require compliant device (example)", applied.Name);
        Assert.Equal("failure", applied.Result);
        Assert.Equal(["compliantDevice"], applied.GrantControls);
        var report = Assert.Single(v.ReportOnly!);
        Assert.Equal("reportOnlyFailure", report.Result);
        Assert.True(report.IsReportOnly);
        Assert.Equal(53000, v.Event.ErrorCode);
        Assert.Equal("Device is not in required device state", v.Event.FailureReason);
        Assert.True(v.CaDetailsAvailable);
        Assert.Contains(v.Notes, n => n.Contains("may have been changed since"));
    }

    [Fact]
    public async Task One_match_is_selected_for_the_person_and_a_wrong_password_is_not_labelled_as_a_policy()   // test 5 (one match), test 2 (data)
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Priya), default);
        var e = Assert.Single(c.Events);
        Assert.Equal([e.Id], c.SelectedSignInIds);
        Assert.Equal(50126, e.ErrorCode);
        Assert.Equal("notApplied", e.CaStatus);
        Assert.Empty(rig.Svc.View(Consultant, c.CaseId, e.Id).Applied!);
    }

    [Fact]
    public async Task A_whole_day_search_with_many_matches_leaves_the_choice_to_the_person()   // test 5 (several matches)
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Jordan, time: null), default);
        Assert.Equal(6, c.Events.Count);
        Assert.Empty(c.SelectedSignInIds);
        Assert.Contains("21 Dec 00:00 - 22 Dec 00:00", c.InterpretedScope);                                // a whole day crosses midnight, so both dates are shown
    }

    [Fact]
    public async Task No_events_says_why_that_proves_nothing()   // test 6
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Sam), default);
        Assert.Equal(EvidenceStates.NoEvents, c.State);
        Assert.Empty(c.Events);
        Assert.Contains(c.Limitations, l => l.Contains("30 days"));
        Assert.Contains(c.Limitations, l => l.Contains("interactive", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Sam Example", c.InterpretedScope);                                                // the window and filters are on screen
        Assert.DoesNotContain("had no issue", Dump(c), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_window_older_than_the_retention_is_reported_as_that_and_nothing_is_requested()   // test 6, spec section 5
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex, date: "2026-10-01"), default);
        Assert.Equal(EvidenceStates.OutsideRetention, c.State);
        Assert.Equal(EvidenceStatus.Unavailable, c.EvidenceStatus);
        Assert.Equal(0, rig.Src.SignInReads);
    }

    [Fact]
    public async Task A_window_in_the_last_hour_says_recent_sign_ins_can_be_late()
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex, date: "2026-12-22", time: "10:00", tz: "UTC"), default);
        Assert.Contains(c.Limitations, l => l.Contains("last hour"));
    }

    [Fact]
    public async Task Without_Conditional_Access_details_the_evidence_is_partial_and_no_policy_is_named()   // test 4
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Casey), default);
        var e = Assert.Single(c.Events);
        Assert.Null(e.CaPolicies);
        Assert.Equal(EvidenceStatus.Partial, c.EvidenceStatus);
        Assert.Contains(c.Limitations, l => l.Contains("did not return which Conditional Access policies"));

        var v = rig.Svc.View(Consultant, c.CaseId, e.Id);
        Assert.False(v.CaDetailsAvailable);
        Assert.Null(v.Applied);
        Assert.Contains(v.Notes, n => n.Contains("none is named"));
        Assert.DoesNotContain("Require compliant", Dump(c, v));
    }

    [Fact]
    public async Task A_throttled_read_returns_what_it_has_with_the_reason()   // test 11 (service side)
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Riley), default);
        Assert.Equal(EvidenceStates.Throttled, c.State);
        Assert.Equal(EvidenceStatus.Partial, c.EvidenceStatus);
        Assert.Equal(2, c.Events.Count);
        Assert.Contains(c.Limitations, l => l.Contains("limits how fast"));
    }

    [Theory]
    [InlineData(SourceState.NoPermission, EvidenceStates.NoPermission)]
    [InlineData(SourceState.NoLicence, EvidenceStates.NoLicence)]
    [InlineData(SourceState.ConnectorOff, EvidenceStates.ConnectorOff)]
    [InlineData(SourceState.Throttled, EvidenceStates.Throttled)]
    [InlineData(SourceState.Failed, EvidenceStates.Error)]
    public async Task Failure_states_are_never_merged_with_each_other_or_with_no_events(SourceState forced, string expected)
    {
        var rig = new Rig();
        rig.Src.ForceState = forced;
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex), default);
        Assert.Equal(expected, c.State);
        Assert.NotEqual(EvidenceStates.NoEvents, c.State);
        Assert.Equal(EvidenceStatus.Unavailable, c.EvidenceStatus);
        Assert.Empty(c.Events);
        if (forced == SourceState.NoPermission) Assert.Equal(["AuditLog.Read.All"], c.MissingPermissions);
    }

    [Fact]
    public async Task More_than_the_event_cap_is_truncated_and_says_so()
    {
        var rig = new Rig(o => o.MaxEvents = 2);
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Jordan, time: null), default);
        Assert.True(c.Truncated);
        Assert.Equal(2, c.Events.Count);
        Assert.Equal(EvidenceStatus.Partial, c.EvidenceStatus);
        Assert.Contains(c.Limitations, l => l.Contains("Only the first 2"));
    }

    [Fact]
    public async Task App_and_correlation_filters_run_in_code_and_unsafe_text_is_refused()
    {
        var rig = new Rig();
        var outlook = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex, app: "Outlook"), default);
        Assert.Equal(["1004"], outlook.Events.Select(e => e.Id));

        var corr = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex, app: null, corr: "c0000000-0000-4000-8000-000000001001"), default);
        Assert.Equal(["1001"], corr.Events.Select(e => e.Id));

        await Assert.ThrowsAsync<ArgumentException>(() => rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex, app: "<script>"), default));
        await Assert.ThrowsAsync<ArgumentException>(() => rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex, corr: "not-a-guid' or 1=1"), default));

        var custom = new Rig(o => o.AppAliases["teams"] = ["Microsoft Teams Web Client"]);               // the alias list is configuration
        var none = await custom.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex), default);
        Assert.Empty(none.Events);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("")]
    public async Task The_person_must_be_a_real_id(string id)
    {
        var rig = new Rig();
        await Assert.ThrowsAsync<ArgumentException>(() => rig.Svc.SearchAsync(Consultant, Req(id), default));
        Assert.Equal(0, rig.Src.Calls);
    }

    // ================= Time window (R7) =================

    [Fact]
    public void The_window_is_set_in_the_chosen_zone_and_is_editable()
    {
        var o = new InvestigationOptions();
        var w = SignInWindow.Compute(Req("x", half: 15), o);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 4, 45, 0, TimeSpan.Zero), w.Utc.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 5, 15, 0, TimeSpan.Zero), w.Utc.To);
        Assert.False(w.ZoneFellBack);
    }

    [Fact]
    public void An_unknown_zone_falls_back_to_UTC_and_says_so()
    {
        var w = SignInWindow.Compute(Req("x", tz: "Mars/Olympus"), new InvestigationOptions());
        Assert.True(w.ZoneFellBack);
        Assert.Equal("UTC", w.Zone);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero), w.Utc.From);
    }

    [Theory]
    [InlineData("2026-12-01", "2026-12-08", null, null)]       // 8 days
    [InlineData("2026-12-21", null, "25:00", null)]
    [InlineData("2026-12-21", null, "10:30", 0)]
    [InlineData("2026-12-21", null, "10:30", 721)]
    [InlineData("21/12/2026", null, null, null)]
    [InlineData("2026-12-21", "2026-12-20", null, null)]
    public void Bad_windows_are_refused(string date, string? end, string? time, int? half) =>
        Assert.Throws<ArgumentException>(() => SignInWindow.Compute(new SignInSearchRequest("x", date, end, time, half, "UTC", null, null), new InvestigationOptions()));

    [Fact]
    public void A_local_time_that_does_not_exist_in_a_clock_change_is_refused()
    {
        // 8 March 2026 02:30 does not exist in New York (clocks jump from 02:00 to 03:00).
        var req = new SignInSearchRequest("x", "2026-03-08", null, "02:30", null, "America/New_York", null, null);
        Assert.Throws<ArgumentException>(() => SignInWindow.Compute(req, new InvestigationOptions()));
    }

    [Fact]
    public void Seven_days_is_the_most_one_search_may_cover()
    {
        var ok = SignInWindow.Compute(new SignInSearchRequest("x", "2026-12-14", "2026-12-20", null, null, "UTC", null, null), new InvestigationOptions());
        Assert.Equal(7, (ok.Utc.To - ok.Utc.From).TotalDays);
    }

    // ================= Cases belong to their creator =================

    [Fact]
    public async Task Another_users_case_looks_exactly_like_a_missing_case()   // test 7 (another user's case)
    {
        var rig = new Rig();
        var c = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex), default);
        var other = Admin;
        var a = Assert.Throws<CaseNotFoundException>(() => rig.Svc.View(other, c.CaseId, "1001"));
        var b = Assert.Throws<CaseNotFoundException>(() => rig.Svc.View(other, "0123456789abcdef01234567", "1001"));
        Assert.Equal(a.Message, b.Message);
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.View(Consultant, c.CaseId, "9999"));          // an event that is not in this case
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.View(Consultant, "../etc", "1001"));
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.View(Consultant, c.CaseId, "1001' or 1=1"));
    }

    [Fact]
    public async Task Cases_expire_after_sixty_minutes_and_each_person_keeps_a_limited_number()
    {
        var rig = new Rig(o => o.MaxCasesPerUser = 3);
        var first = await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex), default);
        rig.Svc.View(Consultant, first.CaseId, "1001");
        rig.Clock.Now = Now.AddMinutes(61);
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.View(Consultant, first.CaseId, "1001"));

        var ids = new List<string>();
        for (var i = 0; i < 4; i++) ids.Add((await rig.Svc.SearchAsync(Consultant, Req(FakeSignInSource.Alex), default)).CaseId);
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.View(Consultant, ids[0], "1001"));            // the oldest was dropped
        rig.Svc.View(Consultant, ids[3], "1001");
    }

    // ================= No AI (test 13) =================

    [Fact]
    public void The_investigation_services_cannot_reach_an_AI_client()
    {
        var types = new[] { typeof(SignInCaseService), typeof(SubjectScope), typeof(InvestigationAccess), typeof(InvestigationAudit), typeof(CaseStore), typeof(GraphSignInSource), typeof(FakeSignInSource) };
        var banned = new[] { typeof(IAdvisorLlm), typeof(IAgentLlm), typeof(AdvisorChatService), typeof(AdvisorAgent) };
        foreach (var t in types)
            foreach (var p in t.GetConstructors().SelectMany(c => c.GetParameters()))
                Assert.DoesNotContain(p.ParameterType, banned);
        // And they do not read the user text through the AI's tokeniser or prompt types either.
        Assert.DoesNotContain(typeof(SignInCaseService).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic),
            f => banned.Contains(f.FieldType));
    }

    // ================= Graph source: fake Graph fixtures =================

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext c, CancellationToken ct) => new("t", DateTimeOffset.UtcNow.AddHours(1));
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext c, CancellationToken ct) => new(GetToken(c, ct));
    }

    private sealed class SeqGraph(params Func<HttpResponseMessage>[] steps) : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Url)> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls.Add((r.Method, Uri.UnescapeDataString(r.RequestUri!.PathAndQuery)));
            return Task.FromResult(steps[Math.Min(Calls.Count - 1, steps.Length - 1)]());
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode code, string body, TimeSpan? retryAfter = null)
    {
        var r = new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (retryAfter is { } ra) r.Headers.RetryAfter = new RetryConditionHeaderValue(ra);
        return r;
    }

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static (GraphSignInSource Source, SeqGraph Fake) Graph(ReportingLimiter? limiter = null, params Func<HttpResponseMessage>[] steps)
    {
        var fake = new SeqGraph(steps);
        var http = new HttpClient(new ReadOnlyGuardHandler { InnerHandler = fake }) { BaseAddress = new Uri("https://graph.microsoft.com") };
        return (new GraphSignInSource(new GraphReader(http, new FakeCredential()), limiter ?? new ReportingLimiter()), fake);
    }

    private static readonly string AlexId = FakeSignInSource.Alex;
    private static readonly DateTimeOffset From = new(2026, 12, 21, 4, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_Graph_source_reads_with_GET_filters_by_user_and_time_follows_paging_and_maps_the_evidence()
    {
        var (src, fake) = Graph(null, () => Reply(HttpStatusCode.OK, Fixture("graph-signins-page1.json")), () => Reply(HttpStatusCode.OK, Fixture("graph-signins-page2.json")));
        var r = await src.ReadSignInsAsync(AlexId, From, From.AddHours(1), 200, default);

        Assert.Equal(2, fake.Calls.Count);
        Assert.All(fake.Calls, c => Assert.Equal(HttpMethod.Get, c.Method));
        Assert.Contains($"userId eq '{AlexId}'", fake.Calls[0].Url);
        Assert.Contains("createdDateTime ge 2026-12-21T04:30:00Z", fake.Calls[0].Url);
        Assert.Contains("createdDateTime le 2026-12-21T05:30:00Z", fake.Calls[0].Url);
        Assert.DoesNotContain("Teams", fake.Calls[0].Url);                                                 // the app is filtered in code, not in OData
        Assert.Equal(SourceState.Ok, r.State);

        Assert.Equal(3, r.Events.Count);                                                                   // the record with no id is left out
        Assert.Contains(r.Limits, l => l.Contains("no id or time"));
        var first = r.Events[0];
        Assert.Equal("failure", first.Outcome);
        Assert.Equal(53000, first.ErrorCode);
        Assert.Equal("The device is not compliant.", first.AdditionalDetails);
        Assert.Equal("c0000000-0000-4000-8000-000000000001", first.CorrelationId);
        Assert.Equal(first.Id, first.RequestId);
        Assert.Equal("203.0.113.9", first.Ip);
        Assert.Equal("Pune, Maharashtra, IN", first.Location);
        Assert.Equal("dev-1", first.DeviceId);
        Assert.Equal("ALEX-LAPTOP", first.DeviceName);
        Assert.Equal("singleFactorAuthentication", first.Requirement);
        Assert.Equal(["compliantDevice"], first.CaPolicies![0].GrantControls);
        Assert.Equal(["signInFrequency"], first.CaPolicies![1].SessionControls);
        Assert.True(first.CaPolicies![1].IsReportOnly);

        var interrupted = r.Events[1];
        Assert.Equal("interrupted", interrupted.Outcome);                                                  // 50076 is an interrupt, not a failure
        Assert.Null(interrupted.CaPolicies);                                                               // no list returned: unavailable, not "none"
        Assert.Empty(r.Events[2].CaPolicies!);                                                             // an empty list: no policy applied
    }

    [Fact]
    public async Task The_cap_is_enforced_and_reported()
    {
        var (src, _) = Graph(null, () => Reply(HttpStatusCode.OK, Fixture("graph-signins-page1.json")), () => Reply(HttpStatusCode.OK, Fixture("graph-signins-page2.json")));
        var r = await src.ReadSignInsAsync(AlexId, From, From.AddHours(1), 1, default);
        Assert.True(r.Truncated);
        Assert.Single(r.Events);
    }

    [Fact]
    public async Task Permission_and_licence_failures_are_different_states_and_the_payload_is_not_kept()
    {
        var (perm, _) = Graph(null, () => Reply(HttpStatusCode.Forbidden, """{"error":{"code":"Authorization_RequestDenied","message":"secret tenant detail"}}"""));
        var p = await perm.ReadSignInsAsync(AlexId, From, From.AddHours(1), 200, default);
        Assert.Equal(SourceState.NoPermission, p.State);
        Assert.Equal(["AuditLog.Read.All"], p.MissingPermissions);
        Assert.DoesNotContain("secret tenant detail", Dump(p));

        var (lic, _) = Graph(null, () => Reply(HttpStatusCode.Forbidden, """{"error":{"code":"Authentication_RequestFromNonPremiumTenantOrB2CTenant","message":"x"}}"""));
        var l = await lic.ReadSignInsAsync(AlexId, From, From.AddHours(1), 200, default);
        Assert.Equal(SourceState.NoLicence, l.State);
        Assert.Empty(l.MissingPermissions);

        var (bad, _) = Graph(null, () => Reply(HttpStatusCode.BadRequest, "{}"));
        Assert.Equal(SourceState.Failed, (await bad.ReadSignInsAsync(AlexId, From, From.AddHours(1), 200, default)).State);
    }

    [Fact]
    public async Task A_throttled_call_is_retried_with_Retry_After_and_then_succeeds()   // test 11 (retried)
    {
        var (src, fake) = Graph(null,
            () => Reply(HttpStatusCode.TooManyRequests, "{}", TimeSpan.Zero),
            () => Reply(HttpStatusCode.TooManyRequests, "{}", TimeSpan.Zero),
            () => Reply(HttpStatusCode.OK, Fixture("graph-signins-page2.json")));
        var r = await src.ReadSignInsAsync(AlexId, From, From.AddHours(1), 200, default);
        Assert.Equal(SourceState.Ok, r.State);
        Assert.Equal(3, fake.Calls.Count);
        Assert.Single(r.Events);
    }

    [Fact]
    public async Task A_call_that_stays_throttled_gives_the_partial_result_with_a_reason()   // test 11 (then partial)
    {
        var page1 = Fixture("graph-signins-page1.json");
        var (src, fake) = Graph(null,
            () => Reply(HttpStatusCode.OK, page1),
            () => Reply(HttpStatusCode.TooManyRequests, "{}", TimeSpan.Zero));
        var r = await src.ReadSignInsAsync(AlexId, From, From.AddHours(1), 200, default);
        Assert.Equal(SourceState.Throttled, r.State);
        Assert.Equal(2, r.Events.Count);                                                                   // page one is kept
        Assert.Contains(r.Limits, l => l.Contains("wait"));
        Assert.Equal(4, fake.Calls.Count);                                                                 // page 1, then page 2 tried three times
    }

    [Fact]
    public async Task The_shared_limiter_stops_a_burst_and_returns_a_throttled_partial_instead_of_waiting()
    {
        var limiter = new ReportingLimiter(permits: 1, window: TimeSpan.FromSeconds(60));
        var (src, fake) = Graph(limiter, () => Reply(HttpStatusCode.OK, Fixture("graph-signins-page2.json")));
        Assert.Equal(SourceState.Ok, (await src.ReadSignInsAsync(AlexId, From, From.AddHours(1), 200, default)).State);
        var second = await src.ReadSignInsAsync(AlexId, From, From.AddHours(1), 200, default);
        Assert.Equal(SourceState.Throttled, second.State);
        Assert.Contains(second.Limits, l => l.Contains("shared limit"));
        Assert.Single(fake.Calls);                                                                         // the second read never reached Graph
    }

    [Fact]
    public async Task The_limiter_lets_calls_through_after_the_window()
    {
        var limiter = new ReportingLimiter(permits: 2, window: TimeSpan.FromMilliseconds(250));
        Assert.True(await limiter.TryAcquireAsync(TimeSpan.FromMilliseconds(10), default));
        Assert.True(await limiter.TryAcquireAsync(TimeSpan.FromMilliseconds(10), default));
        Assert.False(await limiter.TryAcquireAsync(TimeSpan.FromMilliseconds(20), default));
        Assert.True(await limiter.TryAcquireAsync(TimeSpan.FromSeconds(3), default));
    }

    [Fact]
    public async Task Without_credentials_every_call_says_connector_off_and_sends_nothing()
    {
        var fake = new SeqGraph(() => Reply(HttpStatusCode.OK, "{}"));
        var http = new HttpClient(new ReadOnlyGuardHandler { InnerHandler = fake }) { BaseAddress = new Uri("https://graph.microsoft.com") };
        var src = new GraphSignInSource(new GraphReader(http, null), new ReportingLimiter());
        Assert.Equal(SourceState.ConnectorOff, (await src.SearchUsersAsync("alex", default)).State);
        Assert.Equal(SourceState.ConnectorOff, (await src.GetUserAsync(AlexId, default)).State);
        Assert.Equal(SourceState.ConnectorOff, (await src.GroupIdsOfAsync(AlexId, default)).State);
        Assert.Equal(SourceState.ConnectorOff, (await src.ReadSignInsAsync(AlexId, From, From.AddHours(1), 200, default)).State);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task User_search_escapes_quotes_and_ids_must_be_guids()
    {
        var (src, fake) = Graph(null, () => Reply(HttpStatusCode.OK, """{"value":[{"id":"a1e4c000-0000-4000-8000-000000000009","displayName":"Aoife O'Brien","userPrincipalName":"aoife@example.com","accountEnabled":true}]}"""));
        var r = await src.SearchUsersAsync("O'Brien", default);
        Assert.Contains("startswith(userPrincipalName,'O''Brien')", fake.Calls.Single().Url);
        Assert.Equal("Aoife O'Brien", r.Users.Single().DisplayName);
        await Assert.ThrowsAsync<ArgumentException>(() => src.GetUserAsync("x' or true --", default));
        await Assert.ThrowsAsync<ArgumentException>(() => src.GroupIdsOfAsync("../me", default));
        await Assert.ThrowsAsync<ArgumentException>(() => src.ReadSignInsAsync("1 or 1", From, From.AddHours(1), 200, default));
        Assert.Single(fake.Calls);
    }

    [Fact]
    public async Task The_group_check_is_a_GET_and_an_unknown_user_is_not_an_error()
    {
        var (src, fake) = Graph(null, () => Reply(HttpStatusCode.OK, $$"""{"value":[{"id":"{{FakeSignInSource.AllowedGroup}}"}]}"""));
        var g = await src.GroupIdsOfAsync(AlexId, default);
        Assert.Contains(FakeSignInSource.AllowedGroup, g.GroupIds);
        Assert.Equal(HttpMethod.Get, fake.Calls.Single().Method);
        Assert.Contains($"/v1.0/users/{AlexId}/transitiveMemberOf/microsoft.graph.group", fake.Calls.Single().Url);

        var (gone, _) = Graph(null, () => Reply(HttpStatusCode.NotFound, """{"error":{"code":"Request_ResourceNotFound"}}"""));
        var u = await gone.GetUserAsync(AlexId, default);
        Assert.Null(u.User);
        Assert.Equal(SourceState.Ok, u.State);

        var (denied, _) = Graph(null, () => Reply(HttpStatusCode.Forbidden, "{}"));
        var d = await denied.GroupIdsOfAsync(AlexId, default);
        Assert.Equal(SourceState.NoPermission, d.State);
        Assert.Equal(["GroupMember.Read.All"], d.MissingPermissions);
    }

    [Fact]
    public async Task A_missing_permission_for_the_group_check_fails_closed_and_is_not_reported_as_out_of_scope()
    {
        var src = new FailingGroups();
        var scope = new SubjectScope(src, new InvestigationOptions { AllowedGroupIds = [FakeSignInSource.AllowedGroup] });
        var r = await scope.CheckAsync(FakeSignInSource.Alex, default);
        Assert.False(r.Allowed);
        Assert.Equal(SourceState.NoPermission, r.State);
        Assert.Equal(["GroupMember.Read.All"], r.MissingPermissions);
    }

    private sealed class FailingGroups : ISignInEvidenceSource
    {
        public Task<UserSearch> SearchUsersAsync(string q, CancellationToken ct) => Task.FromResult(new UserSearch([], SourceState.Ok, []));
        public Task<UserFetch> GetUserAsync(string id, CancellationToken ct) => Task.FromResult(new UserFetch(new UserCandidate(id, "X", "x@example.com", true), SourceState.Ok, []));
        public Task<GroupFetch> GroupIdsOfAsync(string id, CancellationToken ct) => Task.FromResult(new GroupFetch([], SourceState.NoPermission, ["GroupMember.Read.All"]));
        public Task<SignInRead> ReadSignInsAsync(string id, DateTimeOffset f, DateTimeOffset t, int m, CancellationToken ct) => throw new InvalidOperationException("must not be called");
    }

    [Fact]
    public async Task Reading_a_write_through_the_Graph_pipeline_is_still_blocked()
    {
        var fake = new SeqGraph(() => Reply(HttpStatusCode.OK, "{}"));
        var http = new HttpClient(new ReadOnlyGuardHandler { InnerHandler = fake }) { BaseAddress = new Uri("https://graph.microsoft.com") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => http.PostAsync("/v1.0/users/x/checkMemberGroups", new StringContent("{}")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => http.PatchAsync("/v1.0/identity/conditionalAccess/policies/x", new StringContent("{}")));
        Assert.Empty(fake.Calls);
    }
}
