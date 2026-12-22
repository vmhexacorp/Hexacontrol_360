namespace HexaControl.Core;

/// <summary>
/// Deterministic Policy Advisor. Output is assembled only from catalogue entries; a recommendation whose
/// controlId is not in the catalogue cannot exist (validated at construction). No tenant writes. The engine itself never
/// calls an LLM: AdvisorChatService may let a model choose a scenarioId or phrase a summary, but every structured field
/// of an AdvisorResult is produced here.
/// </summary>
public sealed class AdvisorEngine
{
    public const string RecommendationOnly = "recommendation-only";
    public const string DraftLabel = "DRAFT, NOT DEPLOYED";

    private readonly CatalogueData _cat;
    private readonly Dictionary<string, ControlDefinition> _controls;

    public AdvisorEngine(CatalogueData catalogue)
    {
        _cat = catalogue;
        _controls = catalogue.Controls.ToDictionary(c => c.ControlId, StringComparer.Ordinal);
        if (catalogue.Scopes.Count == 0 || catalogue.Modes.Count == 0)
            throw new InvalidOperationException("Catalogue must define at least one scope and one mode.");
        foreach (var m in catalogue.Modes)
            if (!catalogue.Rollout.ContainsKey(m.Id))
                throw new InvalidOperationException($"Catalogue has no rollout stages for mode '{m.Id}'.");
        foreach (var s in catalogue.Scenarios)
            foreach (var r in s.Recommendations)
                if (!_controls.ContainsKey(r.ControlId))
                    throw new InvalidOperationException($"Scenario {s.ScenarioId} references unknown control '{r.ControlId}'.");
    }

    public string CatalogueVersion => _cat.CatalogueVersion;

    private bool _live;

    /// <summary>Same catalogue with tenant-derived scope sizes. Scenario content is unchanged, so it stays deterministic.</summary>
    public AdvisorEngine WithLiveScopes(IReadOnlyList<ScopeOption> scopes) =>
        new(_cat with { Scopes = scopes }) { _live = true };

    public ScenarioCatalogue Catalogue() => new(SupportedScenarios(), _cat.Scopes, _cat.Modes);

    private IReadOnlyList<ScenarioInfo> SupportedScenarios() =>
        _cat.Scenarios.Select(s => new ScenarioInfo(s.ScenarioId, s.Chip, s.Prompt, s.Objective.Replace("{target}", "a website or domain"), s.Status, s.Parameter)).ToList();

    /// <summary>Exact id, then chip/prompt text, then a single unambiguous keyword match. Otherwise refuse.</summary>
    public ScenarioDef Resolve(AdvisorRequest req)
    {
        if (!string.IsNullOrWhiteSpace(req.ScenarioId))
        {
            var byId = _cat.Scenarios.FirstOrDefault(s => s.ScenarioId.Equals(req.ScenarioId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
        }
        var text = (req.Prompt ?? "").Trim().ToLowerInvariant();
        if (text.Length > 0)
        {
            var exact = _cat.Scenarios.FirstOrDefault(s =>
                s.Prompt.Equals(text, StringComparison.OrdinalIgnoreCase) || s.Chip.Equals(text, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
            var hits = _cat.Scenarios.Where(s => s.Parameter is null && s.Keywords.Any(k => text.Contains(k.ToLowerInvariant()))).ToList();
            if (hits.Count == 1) return hits[0];
        }
        throw new UnsupportedScenarioException(SupportedScenarios());
    }

    private ScopeOption ResolveScope(string? id) =>
        id is null ? _cat.Scopes[0]
        : _cat.Scopes.FirstOrDefault(s => s.Id == id) ?? throw new ArgumentException($"Unknown scope '{id}'.");

    private ModeOption ResolveMode(string? id) =>
        id is null ? _cat.Modes[0]
        : _cat.Modes.FirstOrDefault(m => m.Id == id) ?? throw new ArgumentException($"Unknown mode '{id}'.");

    /// <summary>Fills {deviceSplit} in catalogue text from the selected scope, so wording never carries stale numbers.</summary>
    private string Fill(string text, ScopeOption scope, string? target = null) =>
        text.Replace("{target}", target ?? "the website").Replace("{deviceSplit}", scope.DevicesReady is { } ready
            ? $"{ready:N0} {(_live ? "" : "sample ")}devices ready; remediate {scope.DevicesNeedingRemediation:N0} first."
            : "Device readiness for this scope is not measured yet.");

    /// <summary>The one value a parametrised scenario takes. Validated here so a client can never put free text into a draft.</summary>
    private static string? TargetFor(ScenarioDef sc, AdvisorRequest req)
    {
        if (sc.Parameter is null) return null;
        if (sc.Parameter == "domain" && DomainName.TryParse(req.Target, out var d, out _))
            return DomainName.IsProtected(d) ? throw new ArgumentException($"{d} is a core Microsoft service. Blocking it can stop sign-in for everyone, so no draft is offered.") : d;
        throw new ArgumentException("Say which website or domain this is about, for example example.com.");
    }

    public ReadinessBasis ReadinessFor(string scenarioId)
    {
        var sc = _cat.Scenarios.FirstOrDefault(s => s.ScenarioId.Equals(scenarioId, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException("Unknown scenario.");
        return new ReadinessBasis(sc.ScenarioId, sc.Chip, sc.Objective.Replace("{target}", "a website or domain"), sc.ReadinessScore, sc.Status,
            sc.Recommendations.SelectMany(r => r.Prerequisites.Select(p => (_controls[r.ControlId].Workload, p))).ToList());
    }

    public AdvisorResult Analyse(AdvisorRequest req, DateTimeOffset now)
    {
        var sc = Resolve(req);
        var target = TargetFor(sc, req);
        var scope = ResolveScope(req.Scope);
        var mode = ResolveMode(req.Mode);

        var recs = sc.Recommendations
            .Select(r => new Recommendation(r.ControlId, _controls[r.ControlId].Workload, Fill(r.Action, scope, target), r.Prerequisites))
            .ToList();

        var assumptions = new List<string>
        {
            _live ? "Scope sizes are counted from the connected tenant (read-only). Scenario content is catalogue knowledge, not tenant data."
                  : "Synthetic sample data; no customer tenant is connected.",
            "Recommendation only: nothing is deployed or changed in any tenant.",
        };
        if (sc.Status is not null) assumptions.Add("Scenario content is a draft pending Microsoft SME validation.");
        if (scope.DevicesReady is null)
            assumptions.Add(_live ? "Device readiness for this scope could not be measured from the tenant."
                                  : "Device readiness split for this scope is a placeholder pending the Product Owner.");

        return new AdvisorResult(
            sc.ScenarioId, Fill(sc.Objective, scope, target), scope, mode, recs,
            new ReadinessSummary(sc.ReadinessScore, recs.Sum(r => r.Prerequisites.Count), sc.Conflicts.Count),
            sc.Conflicts, _cat.Rollout[mode.Id], sc.ValidationTests.Select(t => Fill(t, scope, target)).ToList(), assumptions,
            recs.Select(r => new SourceRef(r.ControlId, _cat.CatalogueVersion)).ToList(),
            AdminReviewRequired: true, RecommendationOnly, sc.Status, now, target);
    }

    public PolicyDraft Draft(AdvisorRequest req)
    {
        var sc = Resolve(req);
        var scope = ResolveScope(req.Scope);
        var mode = ResolveMode(req.Mode);
        var target = TargetFor(sc, req);
        return new PolicyDraft(
            DraftLabel, Fill(sc.Draft.Name, scope, target),
            sc.Parameter is null ? $"{scope.Label} + managed devices" : $"{scope.Label} + devices onboarded to Defender for Endpoint", mode.Label,
            sc.Recommendations.Select(r => $"{_controls[r.ControlId].Workload}: {Fill(r.Action, scope, target)}").ToList(),
            sc.ValidationTests.Select(t => Fill(t, scope, target)).ToList(), sc.Status);
    }

    public ImpactPreview Impact(AdvisorRequest req)
    {
        var sc = Resolve(req);
        var scope = ResolveScope(req.Scope);
        TargetFor(sc, req);
        var placeholder = scope.DevicesReady is null;
        return new ImpactPreview(scope.Users, scope.DevicesReady, scope.DevicesNeedingRemediation, sc.Conflicts.Count, placeholder,
            placeholder ? (_live ? "Device readiness could not be measured for this scope (group not configured or too large to count per user)."
                                 : "Device split for this scope is a placeholder pending the Product Owner.") : null);
    }
}
