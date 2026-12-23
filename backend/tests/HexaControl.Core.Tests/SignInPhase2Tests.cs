using System.Text.Json;
using System.Text.RegularExpressions;
using HexaControl.Core;
using HexaControl.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace HexaControl.Core.Tests;

/// <summary>ENG-002 Phase 2: playbooks, diagnosis, question reading, export, audit rotation, chat hand-off. Invented people at example.com.</summary>
public class SignInPhase2Tests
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
        public readonly InvestigationOptions Opt = new() { Enabled = true, AllowedGroupIds = [FakeSignInSource.AllowedGroup], TenantId = "tenant-1" };
        public readonly Audit Log = new();
        public readonly SignInCaseService Svc;
        public Rig()
        {
            var clock = new Clock(Now);
            var src = FakeSignInSource.Standard(Now);
            Svc = new SignInCaseService(src, new SubjectScope(src, Opt), new CaseStore(Opt, clock), new InvestigationAudit(Log, Opt, clock), Opt, clock, Pb);
        }
        public Task<SignInCase> Search(string user, string? time = "10:30") =>
            Svc.SearchAsync(Me, new(user, "2026-12-21", null, time, null, "Asia/Kolkata", null, null), default);
    }

    private static SignInCaseEvent Ev(string id, int code, string? reason, string outcome, string? caStatus = null, IReadOnlyList<CaPolicyResult>? ca = null,
        string app = "Microsoft Teams", int minute = 0) =>
        new(id, new DateTimeOffset(2026, 12, 21, 5, minute, 0, TimeSpan.Zero), app, "Browser", null, id, outcome, code, reason, null, caStatus, ca, "203.0.113.9", "Pune, IN", "dev", "LAPTOP", null);

    private static SignInCase Case(params SignInCaseEvent[] events) =>
        new("0123456789abcdef01234567", "tenant-1", "a1e4c000-0000-4000-8000-000000000001", "Alex Example", new WindowUtc(Now.AddHours(-6), Now.AddHours(-5)), "UTC", null,
            events, [], EvidenceStatus.Complete, EvidenceStates.Ok, [], [], ["Only interactive sign-ins are included."], [], Now, "NOT_DEPLOYED", "Searching: Alex Example, 21 Dec 05:00-06:00 UTC, all apps", false);

    private static Diagnosis Run(SignInCase c) => SignInDiagnosis.Run(c, c.Events.Select(e => e.Id).ToList(), Pb);
    private static CaPolicyResult P(string name, string result, params string[] grant) => new(name, result, grant, []);

    // ================= Playbooks =================

    private static readonly int[] SpecCodes = [0, 50126, 50055, 50053, 50057, 50105, 65001, 50058, 50140, 50072, 50079, 50076, 50074, 53000, 53001, 53002, 53003, 530032, 500121];

    [Fact]
    public void The_playbooks_hold_every_row_of_the_spec_table_and_every_row_is_a_draft()
    {
        Assert.Equal(SpecCodes.Order(), Pb.Entries.Select(e => e.Code!.Value).Order());
        Assert.All(Pb.Entries, e => Assert.Equal("draft-pending-SME", e.Status));
        Assert.Equal("draft-pending-SME", Pb.Fallback.Status);
        Assert.Equal("Wrong user name or password", Pb.For(50126)!.Meaning);                              // wording copied from the spec, not invented
        Assert.Equal("Policy needs a compliant device", Pb.For(53000)!.Meaning);
        Assert.Equal("Look for the following attempt", Pb.For(50076)!.FirstCheck);
        Assert.True(Pb.For(500121)!.SmeToConfirm);
        Assert.Contains("SME to confirm", Pb.For(500121)!.Meaning);
    }

    [Fact]
    public void Playbook_links_are_static_microsoft_links_and_no_text_advises_turning_protection_off()
    {
        foreach (var e in Pb.Entries)
        {
            var cat = Pb.Category(e.Category);
            Assert.NotNull(cat);
            Assert.True(SignInPlaybooks.IsSafeUrl(cat!.PortalUrl), cat.PortalUrl);
            Assert.False(string.IsNullOrWhiteSpace(cat.Prerequisite) || string.IsNullOrWhiteSpace(cat.UserImpact) || string.IsNullOrWhiteSpace(cat.Validate) || string.IsNullOrWhiteSpace(cat.PortalPath));
            var advice = string.Join(" ", e.FirstCheck, cat.Prerequisite, cat.UserImpact, cat.Validate);
            Assert.DoesNotMatch(new Regex(@"\b(disable|exclude|exempt|bypass|turn off|skip)\b", RegexOptions.IgnoreCase), advice);
        }
    }

    [Theory]
    [InlineData("https://learn.microsoft.com/entra/x", true)]
    [InlineData("https://entra.microsoft.com/", true)]
    [InlineData("https://microsoft.com/", true)]
    [InlineData("http://entra.microsoft.com/", false)]
    [InlineData("https://evilmicrosoft.com/", false)]
    [InlineData("https://microsoft.com.evil.example/", false)]
    [InlineData("https://user:pw@entra.microsoft.com/", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("//entra.microsoft.com", false)]
    [InlineData("", false)]
    public void Only_https_microsoft_links_pass(string url, bool ok) => Assert.Equal(ok, SignInPlaybooks.IsSafeUrl(url));

    [Fact]
    public void A_playbook_file_with_a_foreign_link_or_a_repeated_code_is_refused_at_start()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hc-pb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var good = File.ReadAllText(Path.Combine(FindSeed(), "signin-playbooks.json"));
            File.WriteAllText(Path.Combine(dir, "signin-playbooks.json"), good.Replace("https://intune.microsoft.com/", "https://intune.example.net/"));
            Assert.Contains("not a static https microsoft.com link", Assert.Throws<InvalidOperationException>(() => SignInPlaybookLoader.Load(dir)).Message);
            File.WriteAllText(Path.Combine(dir, "signin-playbooks.json"), good.Replace("\"code\": 50055", "\"code\": 50126"));
            Assert.Contains("appears twice", Assert.Throws<InvalidOperationException>(() => SignInPlaybookLoader.Load(dir)).Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ================= Diagnosis rules =================

    [Fact]
    public async Task A_CA_block_names_the_exact_policy_and_failed_control_and_keeps_report_only_apart()   // test 1, test 10
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Alex);
        var d = rig.Svc.Analyze(Me, new(c.CaseId, ["1001"]));

        Assert.Equal(Certainty.Confirmed, d.Certainty);
        Assert.Contains("\"Require compliant device (example)\"", d.Headline);
        Assert.Contains("Policy needs a compliant device", d.Headline);
        var main = d.Findings.First(f => f.Type == "Device (CA)");
        Assert.Contains("needed: compliantDevice", main.Summary);
        Assert.Equal(["1001"], main.EvidenceIds);
        var ro = Assert.Single(d.Findings, f => f.Type == "report-only");
        Assert.Contains("do not explain it", ro.Summary);
        Assert.DoesNotContain("Report-only: block unknown locations", d.Headline);                         // never given as the cause
        Assert.Contains(d.RecommendedChecks, k => k.Text == "Check device compliance in Intune" && k.PortalUrl!.StartsWith("https://intune.microsoft.com"));
        Assert.False(d.MultiEvent);
    }

    [Fact]
    public async Task A_wrong_password_is_not_labelled_as_Conditional_Access()   // test 2
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Priya);
        var d = rig.Svc.Analyze(Me, new(c.CaseId, [c.Events[0].Id]));
        Assert.Equal(Certainty.Confirmed, d.Certainty);
        Assert.Contains("Wrong user name or password", d.Headline);
        Assert.Equal("Credential", d.Findings[0].Type);
        Assert.DoesNotContain("Conditional Access", d.Headline + d.Findings[0].Summary);
        Assert.DoesNotContain("policy that failed", d.Headline + d.Findings[0].Summary);
        Assert.Contains(d.RecommendedChecks, k => k.Text.StartsWith("Confirm the account typed"));
    }

    [Fact]
    public async Task An_MFA_prompt_is_never_read_as_a_failed_MFA_and_a_later_success_is_stated()   // test 3
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Alex);
        var d = rig.Svc.Analyze(Me, new(c.CaseId, ["1002"]));
        Assert.Equal("Interrupted", d.Findings[0].Type);
        Assert.Contains("not a failed sign-in", d.Headline);
        Assert.Contains("does not show that the person failed MFA", d.Findings[0].Summary);
        Assert.DoesNotMatch(new Regex(@"(MFA|multi-factor)\s+(failed|was failed)|failed (the )?(MFA|multi)", RegexOptions.IgnoreCase), (d.Headline + " " + string.Join(" ", d.Findings.Select(f => f.Summary))).Replace("does not show that the person failed MFA", ""));
        var later = Assert.Single(d.Findings, f => f.Type == "later-success");
        Assert.Equal(["1002", "1003"], later.EvidenceIds);
        Assert.Contains("A later sign-in to Microsoft Teams", d.Headline);
        Assert.Contains(d.RecommendedChecks, k => k.Text == "Look for the following attempt");
    }

    [Fact]
    public async Task Several_selected_sign_ins_are_marked_multi_event_and_the_failure_leads()
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Alex);
        var d = rig.Svc.Analyze(Me, new(c.CaseId, c.Events.Select(e => e.Id).ToList()));
        Assert.True(d.MultiEvent);
        Assert.StartsWith("4 sign-ins were analysed together (multi-event). Most important:", d.Headline);
        Assert.Contains("failed", d.Headline);
        Assert.Equal(Enumerable.Range(1, d.Findings.Count), d.Findings.Select(f => f.Rank));
        Assert.True(d.RecommendedChecks.Count <= 3);
    }

    [Fact]
    public async Task Without_policy_detail_it_says_so_and_names_no_policy()   // test 4
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Casey);
        var d = rig.Svc.Analyze(Me, new(c.CaseId, [c.Events[0].Id]));
        Assert.Contains("Conditional Access details are unavailable, so no policy is named", d.Findings[0].Summary);
        Assert.DoesNotContain("The policy that failed", d.Headline + d.Findings[0].Summary);
        Assert.Equal(Certainty.Confirmed, d.Certainty);                                                    // the code and Microsoft's reason state it
        Assert.Contains(d.RecommendedChecks, k => k.Text.Contains("Conditional Access tab"));
    }

    [Fact]
    public void A_53xxx_with_policies_listed_but_none_failing_names_none()
    {
        var d = Run(Case(Ev("1", 53000, "Blocked.", "failure", "failure", [P("Some policy (example)", "success", "mfa"), P("Report only (example)", "reportOnlyFailure", "block")])));
        Assert.Contains("lists no failing policy, so none is named", d.Findings[0].Summary);
        Assert.DoesNotContain("Some policy", d.Headline);
        Assert.DoesNotContain("Report only (example)", d.Headline);
    }

    [Fact]
    public void A_report_only_failure_on_a_successful_sign_in_is_not_the_cause_of_anything()   // test 10
    {
        var d = Run(Case(Ev("1", 0, null, "success", "success", [P("Block risky (example)", "reportOnlyFailure", "block")])));
        Assert.Contains("successfully", d.Headline);
        Assert.DoesNotContain("failed", d.Headline);
        Assert.Contains(d.Findings, f => f.Type == "report-only" && f.Summary.Contains("do not explain it"));
        Assert.Empty(d.RecommendedChecks);
    }

    [Fact]
    public void A_code_with_no_reason_is_unknown_unless_two_pieces_of_evidence_agree()
    {
        var one = Run(Case(Ev("1", 50126, null, "failure", "notApplied", [])));
        Assert.Equal(Certainty.Unknown, one.Certainty);
        Assert.Contains("cannot be confirmed", one.Findings[0].Summary);

        var two = Run(Case(Ev("2", 53000, null, "failure", "failure", [P("Require compliant device (example)", "failure", "compliantDevice")])));
        Assert.Equal(Certainty.Likely, two.Certainty);
        Assert.Contains("error code 53000; Conditional Access status is failure; an applied policy failed", two.Findings[0].Summary);   // the evidence is listed
    }

    [Fact]
    public void An_unlisted_code_and_the_unverified_one_are_shown_as_written_and_not_explained()
    {
        var odd = Run(Case(Ev("1", 99999, "Something Microsoft said.", "failure")));
        Assert.Equal(Certainty.Unknown, odd.Certainty);
        Assert.Contains("Microsoft error code 99999", odd.Headline);
        Assert.Contains("\"Something Microsoft said.\"", odd.Headline);
        Assert.Contains(odd.RecommendedChecks, k => k.Text == "Look up the code" && k.PortalUrl!.StartsWith("https://learn.microsoft.com"));

        var sme = Run(Case(Ev("2", 500121, "Authentication failed during strong authentication request.", "failure")));
        Assert.Equal(Certainty.Unknown, sme.Certainty);
        Assert.Contains("not confirmed by a specialist", sme.Findings[0].Summary);
        Assert.DoesNotContain("SME to confirm", sme.Headline);
    }

    [Fact]
    public void A_success_needs_no_check_and_a_failure_then_success_is_stated()
    {
        var ok = Run(Case(Ev("1", 0, null, "success", minute: 5)));
        Assert.Equal(Certainty.Confirmed, ok.Certainty);
        Assert.Empty(ok.RecommendedChecks);

        var c = Case(Ev("1", 50126, "Invalid username or password.", "failure", minute: 1), Ev("2", 0, null, "success", minute: 9), Ev("3", 0, null, "success", app: "Outlook", minute: 3));
        var d = SignInDiagnosis.Run(c, ["1"], Pb);
        Assert.Contains("A later sign-in to Microsoft Teams at 05:09 UTC succeeded.", d.Headline);          // the Outlook success is a different app
        Assert.DoesNotContain("Outlook", d.Headline);
    }

    [Fact]
    public void Text_from_Microsoft_stays_text_and_the_check_list_never_exceeds_three()
    {
        var d = SignInDiagnosis.Run(Case(
            Ev("1", 53000, "<script>alert(1)</script>", "failure"), Ev("2", 50126, "x", "failure", minute: 1), Ev("3", 50057, "x", "failure", minute: 2),
            Ev("4", 65001, "x", "failure", minute: 3), Ev("5", 50105, "x", "failure", minute: 4)), ["1", "2", "3", "4", "5"], Pb);
        Assert.Equal(3, d.RecommendedChecks.Count);
        Assert.All(d.RecommendedChecks, k => Assert.True(k.PortalUrl is null || SignInPlaybooks.IsSafeUrl(k.PortalUrl)));
        Assert.Contains("<script>", string.Join(" ", d.Findings.Select(f => f.Summary)));                  // kept as plain text for the UI to show as text; export escapes it
    }

    [Fact]
    public async Task No_events_gives_the_limits_and_never_says_the_person_had_no_issue()   // test 6
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Sam);
        var d = rig.Svc.Analyze(Me, new(c.CaseId, []));
        Assert.Equal(Certainty.Unknown, d.Certainty);
        Assert.Contains("does not show that the person had no problem", d.Headline);
        Assert.Contains("non-interactive sign-ins", d.Headline);
        Assert.Contains("30 days", d.Headline);
        Assert.Contains("Sam Example", d.Headline);                                                         // the window and filters are in the answer
        Assert.DoesNotMatch(new Regex("no issue|had no problem\\.", RegexOptions.IgnoreCase), d.Headline.Replace("does not show that the person had no problem", ""));
        Assert.Contains(d.RecommendedChecks, k => k.Text.Contains("Non-interactive tab"));
    }

    [Theory]
    [InlineData(EvidenceStates.NoPermission, "refused access")]
    [InlineData(EvidenceStates.NoLicence, "Entra ID P1 or P2")]
    [InlineData(EvidenceStates.OutsideRetention, "older than the sign-in records")]
    [InlineData(EvidenceStates.Throttled, "slowed the reading")]
    [InlineData(EvidenceStates.ConnectorOff, "not set up")]
    [InlineData(EvidenceStates.Error, "could not be read")]
    public void Each_failure_state_has_its_own_unknown_answer(string state, string phrase)
    {
        var d = SignInDiagnosis.Run(Case() with { State = state, MissingPermissions = ["AuditLog.Read.All"] }, [], Pb);
        Assert.Equal(Certainty.Unknown, d.Certainty);
        Assert.Contains(phrase, d.Headline);
        Assert.DoesNotContain("had no problem", d.Headline);
        Assert.Single(d.Findings, f => f.Type == "no-evidence");
    }

    // ================= Analyze service rules =================

    [Fact]
    public async Task Analyze_checks_ownership_ids_and_count_and_keeps_the_result_on_the_case_and_in_the_audit()
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Alex);
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.Analyze(Other, new(c.CaseId, ["1001"])));
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.Analyze(Me, new(c.CaseId, ["9999"])));
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.Analyze(Me, new("not-a-case", ["1001"])));
        Assert.Throws<ArgumentException>(() => rig.Svc.Analyze(Me, new(c.CaseId, [])));
        Assert.Empty(rig.Log.Events.Where(e => e.Action == "analyze"));

        var d = rig.Svc.Analyze(Me, new(c.CaseId, ["1001", "1001", "1002"]));                                // a repeated id counts once
        var e = Assert.Single(rig.Log.Events, x => x.Action == "analyze");
        Assert.Equal(2, e.ResultCount);
        Assert.Equal("confirmed", e.Outcome);
        Assert.Equal(c.CaseId, e.CaseId);
        Assert.DoesNotContain("example.com", JsonSerializer.Serialize(e));
        Assert.Equal(2, d.AnalysedIds.Count);
    }

    // ================= Reading a question =================

    private static SignInQuestionReading Read(string q, string tz = "Asia/Kolkata") => SignInQuestion.Parse(q, tz, Now, ["teams", "outlook"]);

    [Fact]
    public void The_spec_example_question_fills_every_field()
    {
        var r = Read("Why was Alex Example blocked from Teams yesterday around 10:30?");
        Assert.Equal("Alex Example", r.Person);
        Assert.Equal("2026-12-21", r.Date);
        Assert.Equal("10:30", r.Time);
        Assert.Equal("teams", r.App);
        Assert.Empty(r.Missing);
        Assert.Contains("Check it, then press Search", r.Understood);
    }

    [Theory]
    [InlineData("Why can't priya.example@example.com sign in to Outlook on 2026-12-01 at 9am", "priya.example@example.com", "2026-12-01", "09:00", "outlook")]
    [InlineData("Why couldn't Sam Example sign in on 21 Dec at 3:30pm", "Sam Example", "2026-12-21", "15:30", null)]
    [InlineData("sign-in problem for Jordan Example today", "Jordan Example", "2026-12-22", null, null)]
    [InlineData("Why was Riley Example unable to open Teams on Dec 5", "Riley Example", "2026-12-05", null, "teams")]
    public void Different_phrasings_are_read_with_rules(string q, string person, string date, string? time, string? app)
    {
        var r = Read(q);
        Assert.Equal(person, r.Person);
        Assert.Equal(date, r.Date);
        Assert.Equal(time, r.Time);
        Assert.Equal(app, r.App);
    }

    [Fact]
    public void Missing_things_are_listed_and_a_name_that_is_not_a_name_is_not_taken()
    {
        var r = Read("Why can't I sign in?");
        Assert.Null(r.Person);
        Assert.Equal(["person", "date"], r.Missing);
        Assert.Contains("I still need: person and date", r.Understood);
        Assert.Equal(["person"], Read("sign-in problem yesterday").Missing);
        Assert.Null(Read("Why was someone blocked from Teams yesterday?").Person);
    }

    [Fact]
    public void Odd_input_is_refused_or_harmless()
    {
        Assert.Throws<ArgumentException>(() => Read(new string('a', 301)));
        var r = Read("Why was <script>alert(1)</script> blocked yesterday; DROP TABLE users--");
        Assert.Null(r.Person);
        var utc = SignInQuestion.Parse("sign-in for Sam Example yesterday", "Mars/Nowhere", Now, []);
        Assert.Equal("UTC", utc.TimeZone);
    }

    [Fact]
    public void A_later_day_in_the_year_means_last_year()
    {
        Assert.Equal("2025-12-25", Read("sign-in problem for Sam Example on 25 Dec").Date);
        Assert.Null(Read("sign-in problem for Sam Example on 31 Feb").Date);
    }

    // ================= Export =================

    private static async Task<(Rig Rig, SignInCase Case)> Analysed(string user = "")
    {
        var rig = new Rig();
        var c = await rig.Search(user == "" ? FakeSignInSource.Alex : user);
        rig.Svc.Analyze(Me, new(c.CaseId, c.Events.Select(e => e.Id).ToList()));
        return (rig, c);
    }

    [Fact]
    public async Task JSON_export_has_the_agreed_content_and_leaves_out_IP_and_location_unless_ticked()
    {
        var (rig, c) = await Analysed();
        var plain = rig.Svc.Export(Me, "Mel Example", c.CaseId, new("json"));
        var text = System.Text.Encoding.UTF8.GetString(plain.Content);
        Assert.Equal("application/json", plain.ContentType);
        Assert.Matches(@"^signin-case-[0-9a-f]{8}-20261222\.json$", plain.FileName);
        var doc = JsonDocument.Parse(text).RootElement;
        Assert.Equal("tenant-1", doc.GetProperty("tenantId").GetString());
        Assert.Equal("Mel Example", doc.GetProperty("investigator").GetProperty("name").GetString());
        Assert.Equal(4, doc.GetProperty("events").GetArrayLength());
        Assert.True(doc.GetProperty("findings").GetArrayLength() > 0);
        Assert.True(doc.GetProperty("recommendedChecks").GetArrayLength() > 0);
        Assert.True(doc.GetProperty("limitations").GetArrayLength() > 0);
        Assert.Contains("IP address and location are removed", text);
        foreach (var leak in new[] { "203.0.113.9", "Pune", "alex.example@example.com" }) Assert.DoesNotContain(leak, text);

        var withLoc = System.Text.Encoding.UTF8.GetString(rig.Svc.Export(Me, "Mel Example", c.CaseId, new("json", true)).Content);
        Assert.Contains("203.0.113.9", withLoc);
        Assert.Contains("Pune", withLoc);
        Assert.DoesNotContain("IP address and location are removed", withLoc);
    }

    [Fact]
    public void CSV_cells_that_could_run_as_formulas_are_neutralised()   // test 12
    {
        var evil = new[] { "=cmd|' /C calc'!A0", "+1+1", "-2+3", "@SUM(1)", "\tTAB", "\rCR" };
        var events = evil.Select((v, i) => Ev($"e{i}", 50126, v, "failure", minute: i) with { AdditionalDetails = v, App = v }).ToArray();
        var c = Case(events);
        var f = SignInExport.Build(c, "csv", false, "oid-me", "Mel Example", Now);
        var text = System.Text.Encoding.UTF8.GetString(f.Content).TrimStart('\uFEFF');
        Assert.Equal("text/csv; charset=utf-8", f.ContentType);
        foreach (var v in evil)
        {
            var neutral = "'" + v;
            Assert.True(text.Contains(neutral.Contains('\r') || neutral.Contains(',') ? "\"" + neutral.Replace("\"", "\"\"") + "\"" : neutral), $"not neutralised: {v}");
        }
        Assert.DoesNotMatch(new Regex(@"(^|,)[=+\-@]", RegexOptions.Multiline), string.Join("\n", text.Split("\r\n").Where(l => l.StartsWith("e0") || l.StartsWith("e1"))));
        Assert.DoesNotContain("203.0.113.9", text);                                                         // IP column is off
        Assert.DoesNotContain("IP address", text.Split("\r\n")[0]);
        var with = System.Text.Encoding.UTF8.GetString(SignInExport.Build(c, "csv", true, "oid-me", "Mel", Now).Content);
        Assert.Contains("203.0.113.9", with);
    }

    [Fact]
    public void The_print_view_escapes_everything_and_links_only_to_microsoft()
    {
        var evil = Ev("1", 50126, "<img src=x onerror=alert(1)>", "failure") with { App = "<script>alert(2)</script>" };
        var c = Case(evil) with
        {
            Findings = [new CaseFinding("Credential", Certainty.Confirmed, 1, ["1"], "<b>bold</b> summary")],
            RecommendedChecks = [new("Good check", "https://entra.microsoft.com/", "validate"), new("Bad link", "javascript:alert(3)", "v"), new("Foreign", "https://evil.example/x", "v")],
        };
        var html = System.Text.Encoding.UTF8.GetString(SignInExport.Build(c, "print", false, "oid-me", "<i>Mel</i>", Now).Content);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<b>bold", html);
        Assert.DoesNotContain("<i>Mel", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("href=\"https://entra.microsoft.com/\"", html);
        Assert.DoesNotContain("javascript:", html);
        Assert.DoesNotContain("evil.example", html);
        Assert.DoesNotContain("203.0.113.9", html);
    }

    [Fact]
    public async Task Export_checks_ownership_and_format_audits_each_export_and_stores_nothing()
    {
        var (rig, c) = await Analysed();
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.Export(Other, "x", c.CaseId, new("json")));
        Assert.Throws<CaseNotFoundException>(() => rig.Svc.Export(Me, "x", "nope", new("json")));
        Assert.Throws<ArgumentException>(() => rig.Svc.Export(Me, "x", c.CaseId, new("pdf")));
        Assert.Throws<ArgumentException>(() => rig.Svc.Export(Me, "x", c.CaseId, new(null)));
        Assert.Empty(rig.Log.Events.Where(e => e.Action == "export"));

        rig.Svc.Export(Me, "x", c.CaseId, new("csv"));
        rig.Svc.Export(Me, "x", c.CaseId, new("JSON", true));
        var ex = rig.Log.Events.Where(e => e.Action == "export").ToList();
        Assert.Equal(["csv", "json+location"], ex.Select(e => e.Outcome));
        Assert.All(ex, e => { Assert.Equal(4, e.ResultCount); Assert.DoesNotContain("example.com", JsonSerializer.Serialize(e)); Assert.DoesNotContain("203.0.113", JsonSerializer.Serialize(e)); });
    }

    [Fact]
    public async Task An_export_before_any_diagnosis_says_so()
    {
        var rig = new Rig();
        var c = await rig.Search(FakeSignInSource.Alex);
        var text = System.Text.Encoding.UTF8.GetString(rig.Svc.Export(Me, "x", c.CaseId, new("json")).Content);
        Assert.Contains("No diagnosis was run for this case before it was exported.", text);
    }

    // ================= Audit rotation and trimming =================

    private static string TempAudit() => Path.Combine(Path.GetTempPath(), "hc-rot-" + Guid.NewGuid().ToString("N"), "audit.jsonl");
    private static AuditEvent At(DateTimeOffset t, string id) => new(id, t, "oid", "", "case", "signin-investigation", "", "ok", Action: "search", ResultCount: 1);

    [Fact]
    public void The_audit_file_rotates_each_month_and_the_chain_continues_across_files()
    {
        var path = TempAudit();
        try
        {
            var s = new JsonLinesAuditStore(path);
            s.Append(At(new(2026, 10, 30, 9, 0, 0, TimeSpan.Zero), "a"));
            s.Append(At(new(2026, 10, 31, 9, 0, 0, TimeSpan.Zero), "b"));
            s.Append(At(new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero), "c"));
            s.Append(At(new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero), "d"));

            var dir = Path.GetDirectoryName(path)!;
            Assert.Equal(["audit-2026-10.jsonl", "audit-2026-11.jsonl", "audit.jsonl"], Directory.GetFiles(dir).Select(Path.GetFileName).Order().ToList());
            var all = s.List();
            Assert.Equal(["a", "b", "c", "d"], all.Select(e => e.Id));
            Assert.Equal(all[2].Hash, all[3].PrevHash);                                                     // the last hash was carried into the new file
            Assert.True(s.Verify().Ok);
            Assert.Equal(4, s.Verify().Checked);

            var rotated = Path.Combine(dir, "audit-2026-10.jsonl");
            File.WriteAllText(rotated, File.ReadAllText(rotated).Replace("\"resultCount\":1", "\"resultCount\":7"));
            Assert.False(s.Verify().Ok);                                                                    // an edit in an older file is still caught
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Fact]
    public void Old_files_are_trimmed_after_the_retention_and_the_rest_still_verifies()
    {
        var path = TempAudit();
        try
        {
            var s = new JsonLinesAuditStore(path, retentionDays: 90);
            s.Append(At(new(2026, 6, 10, 9, 0, 0, TimeSpan.Zero), "old"));
            s.Append(At(new(2026, 10, 20, 9, 0, 0, TimeSpan.Zero), "mid"));
            s.Append(At(new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero), "new"));

            Assert.Equal(["mid", "new"], s.List().Select(e => e.Id));                                       // June is older than 90 days; the October file is within 90 days of 10 December
            Assert.True(s.Verify().Ok);
            s.Append(At(new(2027, 1, 20, 9, 0, 0, TimeSpan.Zero), "later"));
            Assert.Equal(["new", "later"], s.List().Select(e => e.Id));
            Assert.True(s.Verify().Ok);

            var strict = new JsonLinesAuditStore(path);                                                     // without trimming switched on, a chain that does not start at the beginning is refused
            Assert.False(strict.Verify().Ok);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [Fact]
    public void Nothing_is_trimmed_by_default_and_a_demo_reset_clears_every_file()
    {
        var path = TempAudit();
        try
        {
            var s = new JsonLinesAuditStore(path);
            s.Append(At(new(2025, 1, 10, 9, 0, 0, TimeSpan.Zero), "old"));
            s.Append(At(new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero), "new"));
            Assert.Equal(2, s.List().Count);
            Assert.True(s.Verify().Ok);
            s.ClearForDemoReset();
            Assert.Empty(s.List());
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!));
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    // ================= Chat hand-off =================

    private sealed class RecordingLlm : IAdvisorLlm
    {
        public int Calls;
        public Task<LlmSelection> SelectAsync(LlmPrompt p, CancellationToken ct) { Calls++; throw new HttpRequestException("no"); }
        public Task<LlmNarration> NarrateAsync(NarrationPrompt p, CancellationToken ct) { Calls++; throw new HttpRequestException("no"); }
    }

    private static (AdvisorChatService Chat, RecordingLlm Llm, FakeSignInSource Src) Chat(bool enabled)
    {
        var seed = SeedLoader.Load(FindSeed());
        var clock = new Clock(Now);
        var demo = new DemoService(seed, new AdvisorEngine(seed.Catalogue), new Audit(), clock);
        var llm = new RecordingLlm();
        var src = FakeSignInSource.Standard(Now);
        var chat = new AdvisorChatService(demo, new AdvisorLlmOptions { Mode = AdvisorLlmModes.LlmWithFallback }, clock, NullLogger<AdvisorChatService>.Instance, llm, null,
            new AdvisorFeatureOptions { UserLevelEvidence = true }, null, null, null, new InvestigationOptions { Enabled = enabled });
        return (chat, llm, src);
    }

    [Fact]
    public async Task A_sign_in_question_in_the_chat_is_handed_to_the_screen_without_reading_anything_or_calling_the_AI()
    {
        var (chat, llm, src) = Chat(true);
        var r = await chat.ChatAsync(new("Why was Alex Example blocked from Teams yesterday?", null, null, null, null, "Asia/Kolkata", null, null), "oid-me", default, canSeeUserLevel: true);
        var a = r.Answer!;
        Assert.Equal(RequestTypes.Investigation, a.RequestType);
        Assert.Equal(AnswerStatus.Answered, a.Status);
        var next = Assert.Single(a.NextActions);
        Assert.Equal("open-signin", next.Kind);
        Assert.Equal("Open the sign-in investigation screen", next.Label);
        Assert.Contains("Nothing has been read from your tenant yet.", a.Unknowns);
        Assert.Equal(0, llm.Calls);
        Assert.Equal(0, src.Calls);
    }

    [Fact]
    public async Task A_viewer_still_gets_403_and_with_the_screen_off_the_old_behaviour_is_unchanged()
    {
        var (on, _, _) = Chat(true);
        await Assert.ThrowsAsync<UserLevelForbiddenException>(() => on.ChatAsync(new("Why was Alex Example blocked from Teams yesterday?", null, null, null, null, "UTC", null, null), "oid", default, canSeeUserLevel: false));
        var (off, _, _) = Chat(false);
        var r = await off.ChatAsync(new("Why was Alex Example blocked from Teams yesterday?", null, null, null, null, "UTC", null, null), "oid", default, canSeeUserLevel: true);
        Assert.DoesNotContain(r.Answer!.NextActions, n => n.Kind == "open-signin");
    }
}
