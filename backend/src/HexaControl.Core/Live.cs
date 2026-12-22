namespace HexaControl.Core;

/// <summary>Aggregated, normalized result for one live workload. Counts only: no names, UPNs or raw payloads.</summary>
public sealed record LiveWorkload(string Workload, int? Score, int Improvements, IReadOnlyList<string> Facts, IReadOnlyList<Priority> Priorities)
{
    /// <summary>Drill-down findings, same order as Facts. Null when a workload only has facts.</summary>
    public IReadOnlyList<Finding>? Findings { get; init; }
}

public sealed record LiveSnapshot(
    string? TenantName, IReadOnlyList<LiveWorkload> Workloads, IReadOnlyList<ConnectorHealth> Health, DateTimeOffset CollectedAt)
{
    /// <summary>Cross-workload conflicts derived from live counts. Empty when the needed workloads did not load.</summary>
    public IReadOnlyList<ConflictRow> Conflicts { get; init; } = [];
    /// <summary>Readiness rows validated from live licences and counts. Null when nothing could be validated.</summary>
    public LiveReadiness? Readiness { get; init; }
    /// <summary>Improvement backlog generated from live findings, highest risk first.</summary>
    public IReadOnlyList<PlanItem> Plan { get; init; } = [];
    /// <summary>Advisor scope sizes counted from the tenant. Null when users could not be counted.</summary>
    public IReadOnlyList<ScopeOption>? Scopes { get; init; }
}

public sealed record LiveReadiness(IReadOnlyList<ReadinessRow> Rows, ReadinessCounters Counters);

/// <summary>Read-only source of live posture (Phase 2). Implemented in HexaControl.Connectors.</summary>
public interface ILivePostureSource
{
    Task<LiveSnapshot> GetSnapshotAsync(CancellationToken ct);
    /// <summary>Bypasses the cache and re-reads the tenant (used by Validate and Generate).</summary>
    Task<LiveSnapshot> RefreshAsync(CancellationToken ct);
}
