namespace HexaControl.Core;

/// <summary>Append-only audit store. Clear exists solely for the ProductAdmin demo reset.</summary>
public interface IAuditStore
{
    void Append(AuditEvent e);
    IReadOnlyList<AuditEvent> List();
    void ClearForDemoReset();
    /// <summary>Checks the hash chain. Stores that do not chain report ok.</summary>
    AuditVerification Verify() => new(true, List().Count, null, "This store does not chain events.");
}

/// <summary>Each audit event stores the hash of the one before it, so a removed or edited event breaks every later link.</summary>
public static class AuditHash
{
    public const string Genesis = "GENESIS";
    public static string Compute(string prev, AuditEvent e)
    {
        var text = string.Join('|', prev, e.Id, e.Utc.ToUniversalTime().ToString("O"), e.UserObjectId, e.UserDisplayName, e.PackageId, e.Decision, e.Comment, e.Outcome);
        // The investigation fields are part of the hash only when present, so events written before they existed still verify.
        if (e.SubjectObjectId is not null || e.TenantId is not null || e.CaseId is not null || e.Window is not null || e.Action is not null || e.ResultCount is not null)
            text += "|" + string.Join('|', e.SubjectObjectId, e.TenantId, e.CaseId, e.Window, e.Action, e.ResultCount);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    }
}

/// <summary>
/// Read-only intelligence layer over the seed data plus per-session simulation state
/// (validated readiness, generated plan, simulated connections). Nothing here can write to a tenant.
/// </summary>
public sealed class DemoService(SeedData seed, AdvisorEngine advisor, IAuditStore audit, TimeProvider clock, ILivePostureSource? live = null)
{
    private readonly Lock _gate = new();
    private bool _validated, _planGenerated, _connected;
    private DateTimeOffset? _connectedAt;

    public AdvisorEngine Advisor => advisor;
    public Tenant Tenant() => seed.Tenant;
    public Posture Posture() => seed.Posture;

    public bool IsLive => live is not null;

    public async Task<Tenant> TenantAsync(CancellationToken ct)
    {
        if (live is null) return seed.Tenant;
        var snap = await live.GetSnapshotAsync(ct);
        if (snap.Workloads.Count == 0) return seed.Tenant;   // nothing live loaded: stay clearly synthetic
        return snap.TenantName is { Length: > 0 } n ? new Tenant(n, SyntheticData: false) : seed.Tenant with { SyntheticData = false };
    }

    /// <summary>Seed posture with live workloads overlaid. Workloads with no live connector keep sample data and say so.</summary>
    public async Task<Posture> PostureAsync(CancellationToken ct)
    {
        if (live is null) return seed.Posture;
        var snap = await live.GetSnapshotAsync(ct);
        if (snap.Workloads.Count == 0) return seed.Posture;
        var byName = snap.Workloads.ToDictionary(w => w.Workload, StringComparer.OrdinalIgnoreCase);
        var merged = seed.Posture.Workloads.Select(w =>
            byName.TryGetValue(w.Workload, out var l)
                ? w with { Score = l.Score ?? w.Score, Improvements = l.Improvements, Facts = l.Facts }
                : w with { Facts = [.. w.Facts, "Sample data: no live data for this workload (see Connectors page)"] }).ToList();
        var priorities = snap.Workloads.SelectMany(w => w.Priorities).Take(3).ToList();
        return new Posture((int)Math.Round(merged.Average(w => w.Score)), merged.Sum(w => w.Improvements), merged, priorities);
    }

    public async Task<IReadOnlyList<Finding>?> FindingsAsync(string workload, CancellationToken ct)
    {
        if (live is not null)
        {
            var snap = await live.GetSnapshotAsync(ct);
            var lw = snap.Workloads.FirstOrDefault(x => x.Workload.Equals(workload, StringComparison.OrdinalIgnoreCase));
            if (lw?.Findings is { Count: > 0 } rich)
                return rich.Select(f => f with { CollectedAt = snap.CollectedAt }).ToList();
        }
        var p = await PostureAsync(ct);
        var w = p.Workloads.FirstOrDefault(x => x.Workload.Equals(workload, StringComparison.OrdinalIgnoreCase));
        return w?.Facts
            .Select((f, i) => new Finding($"{w.Workload}-{i + 1}", $"{w.Workload.ToUpperInvariant()}-{(live is null ? "SEED" : "LIVE")}-{i + 1}", f,
                Status: "Sample", Source: "Sample data (no live connector for this workload)"))
            .ToList();
    }

    public async Task<IReadOnlyList<ConnectorHealth>> ConnectorsAsync(CancellationToken ct)
    {
        if (live is null) return Connectors();
        var snap = await live.GetSnapshotAsync(ct);
        var reported = snap.Health.ToDictionary(h => h.Connector, StringComparer.OrdinalIgnoreCase);
        return seed.Connectors
            .Select(c => reported.TryGetValue(c.Connector, out var h) ? h : new ConnectorHealth(c.Connector, "Mock", null, c.Notes))
            .ToList();
    }
    public IReadOnlyList<ConflictRow> Conflicts() => seed.Conflicts;

    /// <summary>Live conflicts derived from collected counts; falls back to the seed rows when nothing live loaded.</summary>
    public async Task<IReadOnlyList<ConflictRow>> ConflictsAsync(CancellationToken ct)
    {
        if (live is null) return seed.Conflicts;
        var snap = await live.GetSnapshotAsync(ct);
        return snap.Workloads.Count == 0 ? seed.Conflicts : snap.Conflicts;
    }

    /// <summary>Advisor with live scope sizes where the tenant could be counted. Unconfigured scopes keep their sample size, labelled.</summary>
    public async Task<AdvisorEngine> AdvisorAsync(CancellationToken ct)
    {
        if (live is null) return advisor;
        var snap = await live.GetSnapshotAsync(ct);
        if (snap.Scopes is null) return advisor;
        var liveById = snap.Scopes.ToDictionary(x => x.Id);
        var merged = advisor.Catalogue().Scopes
            .Select(sc => liveById.TryGetValue(sc.Id, out var l) && l.Users > 0 ? l
                : sc with { Label = $"{sc.Label} (sample: set Graph:ScopeGroups:{sc.Id})" })
            .ToList();
        return advisor.WithLiveScopes(merged);
    }

    public async Task<ReadinessReport> ReadinessAsync(CancellationToken ct)
    {
        if (live is null) return Readiness();
        var snap = await live.GetSnapshotAsync(ct);
        return LiveReadinessReport(snap);
    }

    /// <summary>Validate re-reads the tenant, then shows the live states.</summary>
    public async Task<ReadinessReport> ValidateReadinessAsync(CancellationToken ct)
    {
        if (live is null) return ValidateReadiness();
        var snap = await live.RefreshAsync(ct);
        lock (_gate) _validated = true;
        return LiveReadinessReport(snap);
    }

    private ReadinessReport LiveReadinessReport(LiveSnapshot snap)
    {
        if (snap.Readiness is null) return Readiness();
        bool v; lock (_gate) v = _validated;
        var rows = v ? snap.Readiness.Rows : snap.Readiness.Rows.Select(r => r with { Readiness = "Checking" }).ToList();
        return new ReadinessReport(v, rows, snap.Readiness.Counters);
    }

    public async Task<Plan> PlanAsync(CancellationToken ct)
    {
        if (live is null) return Plan();
        var snap = await live.GetSnapshotAsync(ct);
        return LivePlan(snap);
    }

    public async Task<Plan> GeneratePlanAsync(CancellationToken ct)
    {
        if (live is null) return GeneratePlan();
        var snap = await live.RefreshAsync(ct);
        lock (_gate) _planGenerated = true;
        return LivePlan(snap);
    }

    private Plan LivePlan(LiveSnapshot snap)
    {
        if (snap.Plan.Count == 0) return Plan();
        lock (_gate) return new Plan(snap.Plan, _planGenerated ? seed.Plan.Timeline : null);
    }

    public IReadOnlyList<Finding>? Findings(string workload)
    {
        var w = seed.Posture.Workloads.FirstOrDefault(x => x.Workload.Equals(workload, StringComparison.OrdinalIgnoreCase));
        return w?.Facts
            .Select((f, i) => new Finding($"{w.Workload}-{i + 1}", $"{w.Workload.ToUpperInvariant()}-SEED-{i + 1}", f))
            .ToList();
    }

    public ReadinessReport Readiness()
    {
        lock (_gate)
        {
            var rows = seed.Readiness.Rows
                .Select(r => new ReadinessRow(r.Capability, r.ObservedState, _validated ? r.ValidatedState : "Checking", r.Action))
                .ToList();
            return new ReadinessReport(_validated, rows, seed.Readiness.Counters);
        }
    }

    public ReadinessReport ValidateReadiness()
    {
        lock (_gate) _validated = true;
        return Readiness();
    }

    public Plan Plan()
    {
        lock (_gate) return new Plan(seed.Plan.Items, _planGenerated ? seed.Plan.Timeline : null);
    }

    public Plan GeneratePlan()
    {
        lock (_gate) _planGenerated = true;
        return Plan();
    }

    public ApprovalPackage Package() => seed.Approval.Package;

    public DecisionResult Decide(string userObjectId, string userDisplayName, DecisionRequest req)
    {
        if (req.PackageId != seed.Approval.Package.PackageId) throw new ArgumentException("Unknown package.");
        if (req.Decision is null || !seed.Approval.Outcomes.TryGetValue(req.Decision, out var outcome))
            throw new ArgumentException("Decision must be 'approve' or 'request-change'.");
        var comment = (req.Comment ?? "").Trim();
        if (comment.Length > 500) throw new ArgumentException("Comment is limited to 500 characters.");

        var ev = new AuditEvent(Guid.NewGuid().ToString(), clock.GetUtcNow(), userObjectId, userDisplayName,
            req.PackageId, req.Decision, comment, outcome);
        audit.Append(ev);
        return new DecisionResult(outcome, ProductionChange: false, ev);
    }

    public AuditVerification VerifyAudit() => audit.Verify();

    public IReadOnlyList<AuditEvent> Audit() => audit.List().OrderByDescending(e => e.Utc).ToList();

    public IReadOnlyList<ConnectorHealth> Connectors()
    {
        lock (_gate)
            return seed.Connectors
                .Select(c => new ConnectorHealth(c.Connector, _connected ? "Healthy" : "Not connected", _connectedAt, null))
                .ToList();
    }

    public IReadOnlyList<ConnectorHealth> SimulateConnection()
    {
        lock (_gate) { _connected = true; _connectedAt = clock.GetUtcNow(); }
        return Connectors();
    }

    public void Reset()
    {
        lock (_gate) { _validated = _planGenerated = _connected = false; _connectedAt = null; }
        audit.ClearForDemoReset();
    }
}
