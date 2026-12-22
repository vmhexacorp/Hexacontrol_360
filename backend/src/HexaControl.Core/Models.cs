namespace HexaControl.Core;

// ---- Posture ----
public sealed record WorkloadPosture(string Workload, string Label, int Score, int Improvements, string Color, IReadOnlyList<string> Facts);
public sealed record Priority(string Title, string Detail, string Severity);
public sealed record Posture(int OverallScore, int PrioritizedGaps, IReadOnlyList<WorkloadPosture> Workloads, IReadOnlyList<Priority> Priorities);
/// <summary>
/// One finding in a workload drill-down. Detail holds aggregate evidence only (counts, buckets, policy and control names):
/// no UPNs, user names or device names (NFR-06). Status is one of Healthy, Attention, Critical, Unavailable, Info, Sample.
/// </summary>
public sealed record Finding(string FindingId, string ControlId, string CurrentState,
    string? RecommendedState = null, string? AffectedScope = null, string? BusinessImpact = null, string? NextAction = null,
    string? Status = null, string? Source = null, FindingDetail? Detail = null, DateTimeOffset? CollectedAt = null);
public sealed record DetailMetric(string Label, string Value, string? Tone = null);
public sealed record BreakdownItem(string Label, int Count, string? Tone = null);
public sealed record DetailBreakdown(string Title, IReadOnlyList<BreakdownItem> Items, string? Note = null);
public sealed record DetailTable(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, string? Note = null);
public sealed record FindingDetail(
    IReadOnlyList<DetailMetric>? Metrics = null, IReadOnlyList<DetailBreakdown>? Breakdowns = null, IReadOnlyList<DetailTable>? Tables = null);
public sealed record ConflictRow(string Control, string Observed, string Conflict, string Tone, string Recommendation);
public sealed record Tenant(string TenantName, bool SyntheticData);

// ---- Catalogue (versioned, hand-edited by the Product Owner) ----
public sealed record ScopeOption(string Id, string Label, int Users, int? DevicesReady, int? DevicesNeedingRemediation);
public sealed record ModeOption(string Id, string Label);
public sealed record RolloutStage(string Stage, string Detail);
public sealed record ControlDefinition(string ControlId, string Workload, string Name, string Source, string Severity);
public sealed record RecommendationSeed(string ControlId, string Action, IReadOnlyList<string> Prerequisites);
public sealed record DraftSeed(string Name, string? Scope);
public sealed record ScenarioDef(
    string ScenarioId, string Chip, string Prompt, string Objective, string? Status,
    IReadOnlyList<string> Keywords, int? ReadinessScore,
    IReadOnlyList<RecommendationSeed> Recommendations, IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> ValidationTests, DraftSeed Draft, string? Parameter = null);
public sealed record CatalogueData(
    string CatalogueVersion, IReadOnlyList<ScopeOption> Scopes, IReadOnlyList<ModeOption> Modes,
    IReadOnlyDictionary<string, IReadOnlyList<RolloutStage>> Rollout,
    IReadOnlyList<ControlDefinition> Controls, IReadOnlyList<ScenarioDef> Scenarios);

// ---- Advisor API ----
public sealed record ScenarioInfo(string ScenarioId, string Chip, string Prompt, string Objective, string? Status, string? Parameter = null);
public sealed record ScenarioCatalogue(IReadOnlyList<ScenarioInfo> Scenarios, IReadOnlyList<ScopeOption> Scopes, IReadOnlyList<ModeOption> Modes);
public sealed record AdvisorRequest(string? ScenarioId, string? Prompt, string? Scope, string? Mode, string? Target = null);
public sealed record Recommendation(string ControlId, string Workload, string Action, IReadOnlyList<string> Prerequisites);
/// <summary>Score is the Product-Owner-authored value; Prerequisites and Conflicts are the lengths of the generated lists.</summary>
public sealed record ReadinessSummary(int? Score, int Prerequisites, int Conflicts);
public sealed record SourceRef(string ControlId, string CatalogueVersion);
public sealed record AdvisorResult(
    string ScenarioId, string Objective, ScopeOption Scope, ModeOption EnforcementMode,
    IReadOnlyList<Recommendation> Recommendations, ReadinessSummary Readiness, IReadOnlyList<string> Conflicts,
    IReadOnlyList<RolloutStage> Rollout, IReadOnlyList<string> ValidationTests,
    IReadOnlyList<string> Assumptions, IReadOnlyList<SourceRef> Sources,
    bool AdminReviewRequired, string Mode, string? Status, DateTimeOffset GeneratedAt, string? Target = null);
public sealed record PolicyDraft(string Label, string Name, string Scope, string EnforcementMode,
    IReadOnlyList<string> Conditions, IReadOnlyList<string> Validation, string? Status);
public sealed record ImpactPreview(int UsersInScope, int? DevicesReady, int? DevicesNeedingRemediation, int Conflicts, bool Placeholder, string? Note);

// ---- Readiness ----
public sealed record ReadinessCounters(int ReadyPercent, int PrerequisiteGaps, int Conflicts);
public sealed record ReadinessRowSeed(string Capability, string ObservedState, string Action, string ValidatedState);
public sealed record ReadinessSeed(ReadinessCounters Counters, IReadOnlyList<ReadinessRowSeed> Rows);
public sealed record ReadinessRow(string Capability, string ObservedState, string Readiness, string Action);
public sealed record ReadinessReport(bool Validated, IReadOnlyList<ReadinessRow> Rows, ReadinessCounters Counters);

// ---- Plan ----
public sealed record PlanItem(int Priority, string Title, string Risk, string Tone, string Effort, string Status, string Bucket);
public sealed record PlanWeek(int Week, string Name, string Detail);
public sealed record PlanSeed(IReadOnlyList<PlanItem> Items, IReadOnlyList<PlanWeek> Timeline);
public sealed record Plan(IReadOnlyList<PlanItem> Items, IReadOnlyList<PlanWeek>? Timeline);

// ---- Approval and audit ----
public sealed record ApprovalPackage(string PackageId, string Name, string Scope, string Mode, string Duration, IReadOnlyList<string> Evidence, string Rollback);
public sealed record ApprovalSeed(ApprovalPackage Package, IReadOnlyDictionary<string, string> Outcomes);
public sealed record AuditEvent(
    string Id, DateTimeOffset Utc, string UserObjectId, string UserDisplayName, string PackageId, string Decision, string Comment, string Outcome,
    string? PrevHash = null, string? Hash = null,
    // ENG-002 sign-in investigations. All optional: older events have none of them and their hashes are unchanged.
    string? SubjectObjectId = null, string? TenantId = null, string? CaseId = null, string? Window = null, string? Action = null, int? ResultCount = null);
public sealed record AuditVerification(bool Ok, int Checked, int? BrokenAtIndex, string Note);
public sealed record DecisionRequest(string? PackageId, string? Decision, string? Comment);
public sealed record DecisionResult(string Outcome, bool ProductionChange, AuditEvent AuditEvent);

// ---- Connectors ----
public sealed record ConnectorSeed(string Connector, string Notes);
public sealed record ConnectorHealth(string Connector, string State, DateTimeOffset? LastCollection, string? ErrorMessage);

public sealed record SeedData(
    Tenant Tenant, Posture Posture, IReadOnlyList<ConflictRow> Conflicts, CatalogueData Catalogue,
    ReadinessSeed Readiness, PlanSeed Plan, ApprovalSeed Approval, IReadOnlyList<ConnectorSeed> Connectors);

/// <summary>Raised when free text does not map to a supported scenario. Never guess.</summary>
public sealed class UnsupportedScenarioException(IReadOnlyList<ScenarioInfo> supported)
    : Exception("The advisor only supports the listed scenarios. Choose one of them.")
{
    public IReadOnlyList<ScenarioInfo> Supported { get; } = supported;
}
