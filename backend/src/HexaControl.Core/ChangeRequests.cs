using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HexaControl.Core;

public static class ChangeStatus
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string ChangeRequested = "ChangeRequested";
    public const string Withdrawn = "Withdrawn";
}

/// <summary>
/// The exact content being approved, rebuilt on the server from the validated catalogue. Immutable once submitted: its SHA-256
/// is recorded on the request and re-checked at decision time, so what was approved is provably what was submitted.
/// </summary>
public sealed record ChangePackage(
    string ScenarioId, string Name, string ScopeId, string Scope, string ModeId, string Mode,
    IReadOnlyList<string> Conditions, IReadOnlyList<RolloutStage> Rollout, IReadOnlyList<string> Validation,
    IReadOnlyList<string> Prerequisites, IReadOnlyList<string> Conflicts, IReadOnlyList<string> Evidence,
    string Rollback, string CatalogueVersion, bool DraftPendingSme, string? Target = null);

public sealed record ChangeRequest(
    string Id, DateTimeOffset CreatedUtc, string RequesterOid, string RequesterName, string Note,
    ChangePackage Package, string PackageHash, string Status,
    string? DecidedByOid = null, string? DecidedByName = null, DateTimeOffset? DecidedUtc = null, string? DecisionComment = null);

/// <summary>What the API returns: the request plus hints computed for the caller. The server re-checks every rule on every action.</summary>
public sealed record ChangeRequestView(ChangeRequest Request, bool IsMine, bool CanDecide);

/// <summary>The client names a scenario, scope and mode. It never supplies package content.</summary>
public sealed record SubmitChangeRequest(string? ScenarioId, string? Scope, string? Mode, string? Note, string? Target = null);
public sealed record ChangeDecisionRequest(string? Decision, string? Comment);
public sealed record ChangeDecisionResult(ChangeRequest Request, string Outcome, bool ProductionChange, AuditEvent AuditEvent);

public sealed class ChangeRequestOptions
{
    /// <summary>Lets one person submit and decide. Development only: the app refuses to start with it on elsewhere.</summary>
    public bool AllowSelfApproval { get; set; }
    public int MaxPendingPerUser { get; set; } = 5;
}

public interface IChangeRequestStore
{
    void Append(ChangeRequest r);
    /// <summary>Latest state per request id, newest first.</summary>
    IReadOnlyList<ChangeRequest> List();
    ChangeRequest? Get(string id);
    void Clear();
}

public sealed class InMemoryChangeRequestStore : IChangeRequestStore
{
    private readonly Lock _gate = new();
    private readonly List<ChangeRequest> _log = [];
    public void Append(ChangeRequest r) { lock (_gate) _log.Add(r); }
    public IReadOnlyList<ChangeRequest> List() { lock (_gate) return _log.GroupBy(x => x.Id).Select(g => g.Last()).OrderByDescending(x => x.CreatedUtc).ToList(); }
    public ChangeRequest? Get(string id) { lock (_gate) return _log.LastOrDefault(x => x.Id == id); }
    public void Clear() { lock (_gate) _log.Clear(); }
}

public sealed class ChangeConflictException(string message) : Exception(message);     // 409: wrong state, duplicate, cap reached
public sealed class ChangeForbiddenException(string message) : Exception(message);    // 403: separation of duties, not the requester

/// <summary>
/// Draft-to-approval workflow. Recommendation only: an approval records a human decision and never changes a tenant
/// (ProductionChange is always false). Rules enforced here, not in the UI: server-built package, hash check, pending-only
/// transitions, separation of duties, bounded input, every transition audited.
/// </summary>
public sealed class ChangeRequestService(
    DemoService demo, IAuditStore audit, IChangeRequestStore store, ChangeRequestOptions options, TimeProvider clock)
{
    private readonly Lock _gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex Control = new(@"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]", RegexOptions.Compiled);

    public const string ApprovedOutcome = "Approved for pilot. No production change was made. Applying it needs a separate, security-approved deployment step.";
    public const string ChangeRequestedOutcome = "Change requested. The requester should update the plan and submit it again.";

    public static string HashOf(ChangePackage p) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(p, Json)));

    public async Task<ChangeRequest> SubmitAsync(string oid, string name, SubmitChangeRequest req, CancellationToken ct)
    {
        var sid = (req.ScenarioId ?? "").Trim();
        if (sid.Length == 0) throw new ArgumentException("scenarioId is required.");
        var note = Clean(req.Note, 500, "Note");

        var engine = await demo.AdvisorAsync(ct);
        var areq = new AdvisorRequest(sid, null, req.Scope, req.Mode, req.Target);
        AdvisorResult result; PolicyDraft draft; ImpactPreview impact;
        try
        {
            var sc = engine.Resolve(areq);
            if (!sc.ScenarioId.Equals(sid, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Unknown scenarioId.");
            result = engine.Analyse(areq, clock.GetUtcNow());
            draft = engine.Draft(areq);
            impact = engine.Impact(areq);
        }
        catch (UnsupportedScenarioException) { throw new ArgumentException("Unknown scenarioId."); }

        var package = BuildPackage(result, draft, impact, engine.CatalogueVersion, demo.IsLive);
        return Enqueue(oid, name, note, package);
    }

    /// <summary>
    /// A package the server built itself (a sign-in recommendation). The caller never supplies package content.
    /// It goes through the same pending, hash, separation-of-duties and audit rules as every other request.
    /// </summary>
    public ChangeRequest SubmitServerPackage(string oid, string name, string? note, ChangePackage package) =>
        Enqueue(oid, name, Clean(note, 500, "Note"), package);

    private ChangeRequest Enqueue(string oid, string name, string note, ChangePackage package)
    {
        var hash = HashOf(package);
        var who = Clean(name, 100, "Name");
        var now = clock.GetUtcNow();

        lock (_gate)
        {
            var mine = store.List().Where(r => r.RequesterOid == oid && r.Status == ChangeStatus.Pending).ToList();
            if (mine.FirstOrDefault(r => r.PackageHash == hash) is { } existing) return existing;   // double click / retry: same request
            if (mine.Count >= options.MaxPendingPerUser)
                throw new ChangeConflictException($"You already have {options.MaxPendingPerUser} requests waiting for a decision. Withdraw one or wait for a decision.");

            var cr = new ChangeRequest($"CR-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}", now, oid, who, note, package, hash, ChangeStatus.Pending);
            audit.Append(new AuditEvent(Guid.NewGuid().ToString(), now, oid, who, cr.Id, "submitted", note,
                $"Submitted for approval: {package.Name}. Nothing was deployed."));
            store.Append(cr);
            return cr;
        }
    }

    public ChangeDecisionResult Decide(string oid, string name, string id, ChangeDecisionRequest req)
    {
        var decision = req.Decision;
        if (decision is not ("approve" or "request-change")) throw new ArgumentException("Decision must be 'approve' or 'request-change'.");
        var comment = Clean(req.Comment, 500, "Comment");
        if (decision == "request-change" && comment.Length < 5) throw new ArgumentException("Say what should change (at least 5 characters).");
        var who = Clean(name, 100, "Name");
        var now = clock.GetUtcNow();

        lock (_gate)
        {
            var cr = store.Get(id) ?? throw new KeyNotFoundException("Change request not found.");
            if (cr.Status != ChangeStatus.Pending) throw new ChangeConflictException($"This request is already {Label(cr.Status)}.");
            if (!options.AllowSelfApproval && cr.RequesterOid == oid)
                throw new ChangeForbiddenException("The person who submitted a change cannot decide it. Ask another approver.");
            if (HashOf(cr.Package) != cr.PackageHash)
            {
                audit.Append(new AuditEvent(Guid.NewGuid().ToString(), now, oid, who, cr.Id, "integrity-failure", "",
                    "Decision refused: the stored package no longer matches the hash recorded at submission."));
                throw new ChangeConflictException("Integrity check failed: the package changed after it was submitted. It cannot be decided.");
            }

            var outcome = decision == "approve" ? ApprovedOutcome : ChangeRequestedOutcome;
            var ev = new AuditEvent(Guid.NewGuid().ToString(), now, oid, who, cr.Id, decision, comment, $"{outcome} [package {cr.PackageHash[..12]}]");
            var updated = cr with
            {
                Status = decision == "approve" ? ChangeStatus.Approved : ChangeStatus.ChangeRequested,
                DecidedByOid = oid, DecidedByName = who, DecidedUtc = now, DecisionComment = comment,
            };
            audit.Append(ev);
            store.Append(updated);
            return new ChangeDecisionResult(updated, outcome, ProductionChange: false, ev);
        }
    }

    public ChangeRequest Withdraw(string oid, string name, string id)
    {
        var who = Clean(name, 100, "Name");
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            var cr = store.Get(id) ?? throw new KeyNotFoundException("Change request not found.");
            if (cr.RequesterOid != oid) throw new ChangeForbiddenException("Only the person who submitted a request can withdraw it.");
            if (cr.Status != ChangeStatus.Pending) throw new ChangeConflictException($"This request is already {Label(cr.Status)}.");
            var updated = cr with { Status = ChangeStatus.Withdrawn, DecidedByOid = oid, DecidedByName = who, DecidedUtc = now };
            audit.Append(new AuditEvent(Guid.NewGuid().ToString(), now, oid, who, cr.Id, "withdrawn", "", "Withdrawn by the requester. Nothing was deployed."));
            store.Append(updated);
            return updated;
        }
    }

    public IReadOnlyList<ChangeRequestView> List(string oid) => store.List().Select(r => View(r, oid)).ToList();

    public ChangeRequestView Get(string oid, string id) =>
        store.Get(id) is { } r ? View(r, oid) : throw new KeyNotFoundException("Change request not found.");

    public void Reset() => store.Clear();

    private ChangeRequestView View(ChangeRequest r, string oid)
    {
        var mine = r.RequesterOid == oid;
        return new ChangeRequestView(r, mine, r.Status == ChangeStatus.Pending && (options.AllowSelfApproval || !mine));
    }

    private static ChangePackage BuildPackage(AdvisorResult r, PolicyDraft d, ImpactPreview i, string catalogueVersion, bool live)
    {
        var evidence = new List<string>
        {
            $"{i.UsersInScope:N0} users in scope ({(live ? "counted from the tenant" : "sample data")})",
            i.DevicesReady is { } ready ? $"{ready:N0} devices ready, {i.DevicesNeedingRemediation:N0} need remediation" : "Device readiness for this scope is not measured",
            $"{r.Readiness.Prerequisites} prerequisites and {r.Readiness.Conflicts} policy conflicts identified",
            r.Readiness.Score is { } s ? $"Catalogue readiness {s}%" : "Readiness pending SME validation",
            $"Control catalogue {catalogueVersion}",
        };
        if (r.Target is not null) evidence.Insert(0, $"Website or domain: {r.Target} (domain level, including subdomains)");
        var first = r.Rollout.FirstOrDefault()?.Stage ?? "audit";
        return new ChangePackage(
            r.ScenarioId, d.Name, r.Scope.Id, r.Scope.Label, r.EnforcementMode.Id, r.EnforcementMode.Label,
            d.Conditions, r.Rollout, d.Validation, r.Recommendations.SelectMany(x => x.Prerequisites).Distinct().ToList(), r.Conflicts, evidence,
            r.Target is null
                ? $"Return the policy to {first} (no enforcement) and remove the pilot assignment. Nothing in the tenant changes until an administrator applies this plan."
                : $"Delete the custom network indicator for {r.Target} in Microsoft Defender, or set its action back to Audit. Nothing in the tenant changes until an administrator applies this plan.",
            catalogueVersion, r.Status is not null, r.Target);
    }

    private static string Label(string status) => status switch
    {
        ChangeStatus.Approved => "approved", ChangeStatus.ChangeRequested => "returned for changes", ChangeStatus.Withdrawn => "withdrawn", _ => "decided",
    };

    private static string Clean(string? s, int max, string field)
    {
        s = Control.Replace(s ?? "", " ").Trim();
        if (s.Length > max) throw new ArgumentException($"{field} is limited to {max} characters.");
        return s;
    }
}
