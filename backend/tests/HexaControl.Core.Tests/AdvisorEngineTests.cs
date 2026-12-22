using HexaControl.Core;
using HexaControl.Infrastructure;

namespace HexaControl.Core.Tests;

public class SeedAndAdvisorTests
{
    // data/seed is copied next to the test assembly by the Api project reference.
    private static readonly string SeedDir = FindSeed();
    private static readonly SeedData Seed = SeedLoader.Load(SeedDir);
    private static readonly AdvisorEngine Engine = new(Seed.Catalogue);
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    private static string FindSeed()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "data", "seed"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("data/seed not found"), "data", "seed");
    }

    // ---- Mandatory sample values: fails loudly if someone edits them ----
    [Fact]
    public void Posture_matches_mandatory_sample_values()
    {
        var p = Seed.Posture;
        Assert.Equal(72, p.OverallScore);
        Assert.Equal(23, p.PrioritizedGaps);
        Assert.Equal(
            [("Defender", 74, 12), ("Entra", 68, 8), ("Intune", 81, 6), ("Purview", 54, 16), ("Azure", 76, 9)],
            p.Workloads.Select(w => (w.Label, w.Score, w.Improvements)).ToArray());
        Assert.All(p.Workloads, w => Assert.Equal(4, w.Facts.Count));
        Assert.Equal(3, p.Priorities.Count);
        Assert.Equal(3, Seed.Conflicts.Count);
    }

    [Fact]
    public void Overall_score_is_seeded_not_computed()
    {
        var avg = Seed.Posture.Workloads.Average(w => w.Score);
        Assert.Equal(70.6, avg, 1);
        Assert.NotEqual((int)Math.Round(avg), Seed.Posture.OverallScore);
    }

    // ---- PA-01 golden ----
    [Fact]
    public void PA01_golden()
    {
        var r = Engine.Analyse(new AdvisorRequest("PA-01", null, "finance", "audit-warn-block"), Now);
        Assert.Equal(126, r.Scope.Users);
        Assert.Equal(113, r.Scope.DevicesReady);
        Assert.Equal(13, r.Scope.DevicesNeedingRemediation);
        Assert.Equal(new ReadinessSummary(82, 3, 1), r.Readiness);
        Assert.Equal(["Audit", "Validate false positives", "Warn", "Approved blocking"], r.Rollout.Select(s => s.Stage));
        Assert.True(r.AdminReviewRequired);
        Assert.Equal("recommendation-only", r.Mode);
        Assert.Null(r.Status);
    }

    [Theory]
    [InlineData("PA-01"), InlineData("PA-02"), InlineData("PA-03"), InlineData("PA-04"), InlineData("PA-05"), InlineData("PA-06")]
    public void Readiness_counts_equal_generated_list_lengths(string id)
    {
        var r = Engine.Analyse(new AdvisorRequest(id, null, null, null), Now);
        Assert.Equal(r.Recommendations.Sum(x => x.Prerequisites.Count), r.Readiness.Prerequisites);
        Assert.Equal(r.Conflicts.Count, r.Readiness.Conflicts);
        Assert.True(r.Recommendations.Select(x => x.Workload).Distinct().Count() >= 2, "each scenario coordinates at least two workloads");
        Assert.All(r.Sources, s => Assert.Contains(Seed.Catalogue.Controls, c => c.ControlId == s.ControlId));
        Assert.NotEmpty(r.Assumptions);
    }

    [Theory]
    [InlineData("PA-02"), InlineData("PA-03"), InlineData("PA-04"), InlineData("PA-05"), InlineData("PA-06")]
    public void Draft_scenarios_carry_the_SME_marker_and_no_invented_readiness(string id)
    {
        var r = Engine.Analyse(new AdvisorRequest(id, null, null, null), Now);
        Assert.Equal("draft-pending-SME", r.Status);
        Assert.Null(r.Readiness.Score);
        Assert.Equal("draft-pending-SME", Engine.Draft(new AdvisorRequest(id, null, null, null)).Status);
    }

    // ---- Resolution: never guess ----
    [Theory]
    [InlineData("Protect Finance documents from public AI websites", "PA-01")]
    [InlineData("Secure admins", "PA-02")]
    [InlineData("how do we reduce external sharing with a partner?", "PA-03")]
    [InlineData("we still allow legacy auth", "PA-04")]
    [InlineData("only a compliant device should open email", "PA-05")]
    [InlineData("can we auto-label contracts?", "PA-06")]
    public void Free_text_maps_by_chip_or_keyword(string text, string expected) =>
        Assert.Equal(expected, Engine.Resolve(new AdvisorRequest(null, text, null, null)).ScenarioId);

    [Theory]
    [InlineData("Delete all mailboxes")]
    [InlineData("")]
    [InlineData("protect privileged admins and reduce external sharing")] // matches two scenarios: ambiguous
    public void Unsupported_or_ambiguous_text_is_refused(string text)
    {
        var ex = Assert.Throws<UnsupportedScenarioException>(() => Engine.Resolve(new AdvisorRequest(null, text, null, null)));
        Assert.Equal(Seed.Catalogue.Scenarios.Count, ex.Supported.Count);
    }

    [Fact]
    public void Scope_and_mode_are_reflected_in_the_result()
    {
        var r = Engine.Analyse(new AdvisorRequest("PA-01", null, "all", "audit-only"), Now);
        Assert.Equal(2450, r.Scope.Users);
        Assert.Equal(["Audit", "Validate false positives"], r.Rollout.Select(s => s.Stage));
        Assert.Contains(r.Assumptions, a => a.Contains("placeholder"));
        Assert.True(Engine.Impact(new AdvisorRequest("PA-01", null, "all", null)).Placeholder);
    }

    [Fact]
    public void Draft_is_labelled_not_deployed_and_impact_uses_scope_counts()
    {
        var req = new AdvisorRequest("PA-01", null, "finance", null);
        Assert.Equal("DRAFT, NOT DEPLOYED", Engine.Draft(req).Label);
        var i = Engine.Impact(req);
        Assert.Equal((126, 113, 13, 1, false), (i.UsersInScope, i.DevicesReady, i.DevicesNeedingRemediation, i.Conflicts, i.Placeholder));
    }

    [Fact]
    public void Unknown_scope_is_rejected() =>
        Assert.Throws<ArgumentException>(() => Engine.Analyse(new AdvisorRequest("PA-01", null, "nope", null), Now));

    [Fact]
    public void Catalogue_refusing_unknown_control_ids()
    {
        var bad = Seed.Catalogue with { Controls = Seed.Catalogue.Controls.Skip(1).ToList() };
        Assert.Throws<InvalidOperationException>(() => new AdvisorEngine(bad));
    }

    // ---- Readiness / approval ----
    [Fact]
    public void Validate_flips_rows_to_Ready_except_Defender_endpoint_signal()
    {
        var svc = NewService();
        Assert.All(svc.Readiness().Rows, r => Assert.Equal("Checking", r.Readiness));
        var v = svc.ValidateReadiness();
        Assert.Equal(["Ready", "Ready", "Partial", "Ready"], v.Rows.Select(r => r.Readiness));
        Assert.Equal(new ReadinessCounters(82, 3, 1), v.Counters);
        Assert.Equal("Partial", svc.Readiness().Rows.Single(r => r.Capability == "Defender endpoint signal").Readiness);
    }

    [Fact]
    public void Decisions_create_audit_events_with_the_exact_outcome_text()
    {
        var svc = NewService();
        var a = svc.Decide("oid-1", "Dev Consultant", new DecisionRequest("PKG-FIN-AI-01", "approve", "ok"));
        Assert.Equal("Pilot approved in demo. No production change performed.", a.Outcome);
        Assert.False(a.ProductionChange);
        var c = svc.Decide("oid-1", "Dev Consultant", new DecisionRequest("PKG-FIN-AI-01", "request-change", null));
        Assert.Equal("Change request recorded: reduce pilot scope and extend report-only period.", c.Outcome);
        Assert.Equal(2, svc.Audit().Count);
        Assert.Throws<ArgumentException>(() => svc.Decide("o", "n", new DecisionRequest("PKG-FIN-AI-01", "deploy", null)));
        Assert.Throws<ArgumentException>(() => svc.Decide("o", "n", new DecisionRequest("other", "approve", null)));
    }

    [Fact]
    public void Plan_generates_four_weeks_only_after_request()
    {
        var svc = NewService();
        Assert.Null(svc.Plan().Timeline);
        Assert.Equal(["Validate", "Pilot", "Warn", "Enforce"], svc.GeneratePlan().Timeline!.Select(w => w.Name));
    }

    [Fact]
    public void Connectors_start_not_connected_then_healthy()
    {
        var svc = NewService();
        Assert.All(svc.Connectors(), c => Assert.Equal("Not connected", c.State));
        Assert.All(svc.SimulateConnection(), c => { Assert.Equal("Healthy", c.State); Assert.NotNull(c.LastCollection); });
    }

    [Fact]
    public void Reset_clears_session_state_and_audit()
    {
        var svc = NewService();
        svc.ValidateReadiness(); svc.GeneratePlan(); svc.SimulateConnection();
        svc.Decide("o", "n", new DecisionRequest("PKG-FIN-AI-01", "approve", null));
        svc.Reset();
        Assert.False(svc.Readiness().Validated);
        Assert.Null(svc.Plan().Timeline);
        Assert.Empty(svc.Audit());
    }

    private static DemoService NewService() =>
        new(Seed, Engine, new JsonLinesAuditStore(Path.Combine(Path.GetTempPath(), $"hc-audit-{Guid.NewGuid():N}.jsonl")), TimeProvider.System);
}
