using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Connectors.Graph;

// Purview (and Defender for Cloud Apps alerts) collection. Read-only. Aggregate only: counts, label / policy names, operation names.
// No UPNs, user ids, IPs, file names or case names are read into findings (NFR-06).
//
// Audit-log queries (external sharing, Endpoint DLP) are asynchronous in Graph: POST a query, poll its status, read the records.
// The POST creates a server-side query object, so it is an exception to "GET only" and is allow-listed by exact path in
// ReadOnlyGuardHandler. Results are kept in memory for AuditCacheMinutes so normal page loads never wait for a query.
public sealed partial class GraphPostureSource
{
    public const string PurviewConnector = "Purview";

    private static readonly string[] SharingOperations =
        ["SharingSet", "SharingInvitationCreated", "AnonymousLinkCreated", "CompanyLinkCreated", "SecureLinkCreated", "AddedToSecureLink"];

    private sealed record AuditOutcome(bool Ready, int Total, IReadOnlyDictionary<string, int> ByOp, bool Truncated, DateTimeOffset At);
    private sealed record AuditState(string? Id, DateTimeOffset Started, AuditOutcome? Result);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, AuditState> _audit = [];   // audit steps run in parallel
    private const int AuditWindowDays = 7;
    private const int AuditRecordCap = 10_000;

    // ---- audit query plumbing ----
    private async Task<AuditOutcome> AuditStep(string key, string[] recordTypes, string[]? operations, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        _audit.TryGetValue(key, out var st);
        var cacheFor = TimeSpan.FromMinutes(Math.Max(1, options.Value.AuditCacheMinutes));
        if (st?.Result is { Ready: true } done && now - done.At < cacheFor) return done;

        var id = st?.Id; var started = st?.Started ?? now;
        if (id is not null && now - started > TimeSpan.FromMinutes(30)) id = null;   // abandoned query
        if (id is null)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["displayName"] = $"HexaControl read-only summary ({key})",
                ["filterStartDateTime"] = now.AddDays(-AuditWindowDays).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["filterEndDateTime"] = now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["recordTypeFilters"] = recordTypes,
                ["operationFilters"] = operations,
            }.Where(x => x.Value is not null).ToDictionary(x => x.Key, x => x.Value));
            var created = await graph.QueryAsync("/beta/security/auditLog/queries", body, ct);
            id = Str(created, "id") ?? throw new GraphReadException("Audit query was created but returned no id.");
            started = now;
        }

        var q = await graph.GetAsync($"/beta/security/auditLog/queries/{id}", ct);
        switch (Str(q, "status"))
        {
            case "succeeded":
                var outcome = await ReadAuditRecords(id, ct);
                _audit[key] = new AuditState(null, started, outcome);
                return outcome;
            case "failed" or "cancelled":
                _audit[key] = new AuditState(null, started, st?.Result);
                throw new GraphReadException($"Audit query {Str(q, "status")} (check that Purview Audit is on and the licence includes it).");
            default:
                _audit[key] = new AuditState(id, started, st?.Result);
                return st?.Result ?? new AuditOutcome(false, 0, new Dictionary<string, int>(), false, now);
        }
    }

    private async Task<AuditOutcome> ReadAuditRecords(string id, CancellationToken ct)
    {
        var byOp = new Dictionary<string, int>(); var total = 0; var truncated = false;
        await foreach (var r in graph.PageAsync($"/beta/security/auditLog/queries/{id}/records?$top=1000", ct))
        {
            if (total >= AuditRecordCap) { truncated = true; break; }
            total++;
            var op = Str(r, "operation") ?? "Unknown";
            byOp[op] = byOp.GetValueOrDefault(op) + 1;
        }
        return new AuditOutcome(true, total, byOp, truncated, clock.GetUtcNow());
    }

    // ---- alerts (Graph alerts_v2, filtered by service source) ----
    private sealed record AlertSummary(int Total, int High, int Older30, HashSet<string> Incidents,
        Dictionary<string, int> BySeverity, Dictionary<string, int> ByStatus, Dictionary<string, int> ByCategory, bool Truncated);

    private async Task<AlertSummary> Alerts(string serviceSource, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        int total = 0, high = 0, old = 0; var truncated = false;
        var incidents = new HashSet<string>(); var sev = new Dictionary<string, int>(); var st = new Dictionary<string, int>(); var cat = new Dictionary<string, int>();
        await foreach (var a in graph.PageAsync($"/v1.0/security/alerts_v2?$filter=serviceSource eq '{serviceSource}'&$top=100", ct))
        {
            if (total >= 1000) { truncated = true; break; }
            var status = Str(a, "status") ?? "unknown";
            if (status == "resolved") continue;
            total++;
            var s = Str(a, "severity") ?? "unknown";
            if (s == "high") high++;
            sev[s] = sev.GetValueOrDefault(s) + 1;
            st[status] = st.GetValueOrDefault(status) + 1;
            var c = Str(a, "category") ?? "Uncategorised";
            cat[c] = cat.GetValueOrDefault(c) + 1;
            if (Str(a, "incidentId") is { Length: > 0 } inc) incidents.Add(inc);
            if (Date(a, "createdDateTime") is { } created && now - created > TimeSpan.FromDays(30)) old++;
        }
        return new AlertSummary(total, high, old, incidents, sev, st, cat, truncated);
    }

    private static string FailText(GraphReadException e) =>
        e.Status is System.Net.HttpStatusCode.Forbidden ? "permission or licence missing (HTTP 403)" : e.Status is { } s ? $"HTTP {(int)s}" : "error";

    // ---- Purview workload ----
    private async Task<LiveWorkload> CollectPurview(CancellationToken ct)
    {
        if (!graph.Configured)
            throw new GraphReadException("Graph credentials are not configured (set Graph:ClientSecret via user-secrets, or a certificate).");
        var f = new List<Finding>();

        // Everything below is independent, so it all starts at once. The audit branch is the slow one (Microsoft runs those
        // queries asynchronously), and it now overlaps with the label, alert and eDiscovery calls instead of coming before them.
        async Task<(AuditOutcome?, GraphReadException?)> Step(string key, string[] types, string[]? ops)
        {
            try { return (await AuditStep(key, types, ops, ct), null); }
            catch (GraphReadException e) { return (null, e); }
        }
        async Task<((AuditOutcome?, GraphReadException?) Sharing, (AuditOutcome?, GraphReadException?) Dlp)> AuditBranch()
        {
            var sT = Step("sharing", ["sharePointSharingOperation"], SharingOperations);
            var dT = Step("endpointDlp", ["dlpEndpoint"], null);
            var s = await sT; var d = await dT;
            if (s.Item1 is { Ready: false } || d.Item1 is { Ready: false })
            {
                await Task.Delay(TimeSpan.FromSeconds(8), ct);
                var s2 = s.Item1 is { Ready: false } ? Step("sharing", ["sharePointSharingOperation"], SharingOperations) : Task.FromResult(s);
                var d2 = d.Item1 is { Ready: false } ? Step("endpointDlp", ["dlpEndpoint"], null) : Task.FromResult(d);
                s = await s2; d = await d2;
            }
            return (s, d);
        }
        var auditT = AuditBranch();
        var sensT = SensitivityLabelsFinding(ct);
        var retT = RetentionLabelsFinding(ct);
        var dlpAlertT = AlertFinding(5, "dataLossPrevention", "Purview DLP alerts", "purview-dlp", ct,
            recommended: "DLP alerts are triaged within a day and tuned to cut false positives.",
            impact: "Untriaged DLP alerts are potential data loss that nobody has looked at.",
            next: "Triage high-severity DLP alerts, then tune the policies that produce the most noise.");
        var eDiscT = EDiscoveryFinding(ct);
        var mcasT = AlertFinding(7, "microsoftDefenderForCloudApps", "Defender for Cloud Apps alerts", "mcas", ct,
            recommended: "Cloud app alerts (risky OAuth apps, shadow IT, anomalous activity) are triaged and sanctioned apps are tagged.",
            impact: "Unreviewed cloud app alerts hide risky SaaS use and over-privileged app consents.",
            next: "Triage high-severity alerts, then review unsanctioned apps in the Defender for Cloud Apps portal.");
        await Task.WhenAll(auditT, sensT, retT, dlpAlertT, eDiscT, mcasT);
        var ((sharing, sharingErr), (dlp, dlpErr)) = auditT.Result;

        // 1. Sensitivity labels
        f.Add(sensT.Result);
        // 2. Retention labels
        f.Add(retT.Result);
        // 3. External sharing
        f.Add(AuditFinding(3, sharing, sharingErr, title: "external sharing events", source: "Graph beta · security/auditLog/queries (SharePoint sharing)", permission: "AuditLogsQuery-SharePoint.Read.All",
            recommended: "External sharing is deliberate: anonymous links are rare, expire, and sensitive sites block them.",
            impact: "Anonymous and guest links let content leave the tenant without a sign-in trail you control.",
            next: "Review the busiest sharing operations, tighten anonymous links on sensitive sites and apply label-based sharing limits.",
            warnAbove: 0, tableTitle: "Sharing events by operation"));
        // 4. Endpoint DLP
        f.Add(AuditFinding(4, dlp, dlpErr, title: "Endpoint DLP events", source: "Graph beta · security/auditLog/queries (Endpoint DLP)", permission: "AuditLogsQuery-Endpoint.Read.All",
            recommended: "Endpoint DLP policies are active on onboarded devices and matches are triaged; audit-only rules move to enforcement once tuned.",
            impact: "Matches show sensitive data moving to browsers, USB, cloud or print. Without review nothing changes.",
            next: "Review the most common matches, tune the policy, then move proven rules from audit to block or warn.",
            warnAbove: -1, tableTitle: "Endpoint DLP events by operation"));
        // 5. DLP alerts
        f.Add(dlpAlertT.Result);
        // 6. eDiscovery
        f.Add(eDiscT.Result);
        // 7. Defender for Cloud Apps alerts
        f.Add(mcasT.Result);
        f.Add(Fd("purview", 8, "Cloud app discovery (shadow IT catalogue) is not collected yet", "Info", "Not collected in this build",
            recommended: "Discovered cloud apps are reviewed, scored and sanctioned or blocked.",
            scope: "Discovery.Read.All and Investigation.Read apply to the Defender for Cloud Apps API, which needs the tenant portal URL and POST list calls.",
            impact: "Shadow IT stays invisible in this view until the discovery connector is added.",
            next: "Product Owner to confirm the portal URL (Graph:CloudAppsPortalUrl) so the discovery connector can be built.", null));

        if (f.All(x => x.Status is "Unavailable" or "Info") && f.Any(x => x.Status == "Unavailable"))
            throw new GraphReadException("Purview: every source failed. " + (f.First(x => x.Status == "Unavailable").CurrentState));

        var attention = f.Count(x => x.Status is "Attention" or "Critical");
        List<Priority> prio = _m.GetValueOrDefault("dlpHigh") > 0
            ? [new Priority("Purview DLP alerts", $"{_m["dlpHigh"]} high-severity DLP alerts open", "High")]
            : [];
        // No approved scoring method for Purview yet, so Score stays null and the seeded sample score is kept (labelled in the finding sources).
        return new LiveWorkload("purview", null, attention, f.Select(x => x.CurrentState).ToList(), prio) { Findings = f };
    }

    private async Task<Finding> SensitivityLabelsFinding(CancellationToken ct)
    {
        const string source = "Graph beta · security/dataSecurityAndGovernance/sensitivityLabels";
        string[] paths = ["/beta/security/dataSecurityAndGovernance/sensitivityLabels", "/beta/security/informationProtection/sensitivityLabels"];
        GraphReadException? last = null;
        foreach (var path in paths)
        {
            try
            {
                int total = 0, active = 0, children = 0; var rows = new List<IReadOnlyList<string>>();
                await foreach (var l in graph.PageAsync(path, ct))
                {
                    total++;
                    var isActive = !l.TryGetProperty("isActive", out var ia) || ia.ValueKind != JsonValueKind.False;
                    if (isActive) active++;
                    var isChild = l.TryGetProperty("parent", out var p) && p.ValueKind == JsonValueKind.Object;
                    if (isChild) children++;
                    if (rows.Count < 25) rows.Add([Str(l, "name") ?? Str(l, "displayName") ?? "(unnamed label)", isActive ? "Active" : "Inactive", isChild ? "Sub-label" : "Label"]);
                }
                _m["labels"] = active;
                return Fd("purview", 1, $"{active} sensitivity labels available ({total - active} inactive)",
                    active == 0 ? "Critical" : "Healthy", source,
                    recommended: "A published label taxonomy (for example Public, General, Confidential, Highly Confidential) that users and DLP policies can rely on.",
                    scope: total == 0 ? "No sensitivity labels were returned. Check that labels are created and published." : $"{total} labels ({children} sub-labels), {active} active.",
                    impact: "Without labels there is no consistent way to protect or control sensitive documents.",
                    next: active == 0 ? "Create and publish a baseline label set in Microsoft Purview." : "Check that the labels are published to the pilot scope and used by DLP and auto-labelling rules.",
                    new FindingDetail([M("Labels", total.ToString()), M("Active", active.ToString(), active > 0 ? "ok" : "bad"), M("Sub-labels", children.ToString())],
                        [Bd("Label status", [("Active", active, "ok"), ("Inactive", total - active, "warn")])],
                        rows.Count == 0 ? null : (IReadOnlyList<DetailTable>)[new DetailTable("Labels", ["Label", "Status", "Type"], rows, total > rows.Count ? $"Showing {rows.Count} of {total}." : null)]));
            }
            catch (GraphReadException e) { last = e; }
        }
        return Unavail("purview", 1, $"Sensitivity labels unavailable: {FailText(last!)}", source, "InformationProtectionPolicy.Read.All (or SensitivityLabels.Read.All)");
    }

    private async Task<Finding> RetentionLabelsFinding(CancellationToken ct)
    {
        const string source = "Graph · security/labels/retentionLabels";
        try
        {
            int total = 0, inUse = 0; var behavior = new Dictionary<string, int>(); var after = new Dictionary<string, int>();
            await foreach (var l in graph.PageAsync("/v1.0/security/labels/retentionLabels", ct))
            {
                total++;
                if (Bool(l, "isInUse")) inUse++;
                var b = Str(l, "behaviorDuringRetentionPeriod") ?? "unknown"; behavior[b] = behavior.GetValueOrDefault(b) + 1;
                var a = Str(l, "actionAfterRetentionPeriod") ?? "unknown"; after[a] = after.GetValueOrDefault(a) + 1;
            }
            return Fd("purview", 2, $"{total} retention labels; {inUse} in use", total == 0 ? "Attention" : "Healthy", source,
                recommended: "Retention labels cover the records and regulated content the business must keep or delete on a schedule.",
                scope: total == 0 ? "No retention labels were returned." : $"{total - inUse} of {total} labels are not applied anywhere.",
                impact: "Unmanaged content is either kept forever (risk, cost) or deleted too early (compliance).",
                next: "Confirm which content needs retention or records labels, then publish them.",
                new FindingDetail([M("Retention labels", total.ToString()), M("In use", inUse.ToString(), inUse > 0 ? "ok" : "warn")],
                    [Bd("During retention", Top(behavior, 6, null, Nice)), Bd("After retention", Top(after, 6, null, Nice))], null));
        }
        catch (GraphReadException e)
        {
            return Unavail("purview", 2, $"Retention labels unavailable: {FailText(e)}", source, "RecordsManagement.Read.All");
        }
    }

    private Finding AuditFinding(int n, AuditOutcome? r, GraphReadException? err, string title, string source, string permission,
        string recommended, string impact, string next, int warnAbove, string tableTitle)
    {
        if (err is not null) return Unavail("purview", n, $"{Nice(title)} unavailable: {FailText(err)}", source, permission);
        if (r is null || !r.Ready)
        {
            return Fd("purview", n, $"{Nice(title)}: audit query running; results appear on the next refresh", "Info", source,
                recommended, "Microsoft runs audit-log queries asynchronously (often a few minutes).", impact, "Refresh in a few minutes.", null);
        }
        var key = n == 3 ? "sharing" : "endpointDlp";
        _m[key + "Events"] = r.Total;
        var rows = r.ByOp.OrderByDescending(x => x.Value).Take(10).Select(x => (IReadOnlyList<string>)[Nice(x.Key), x.Value.ToString("N0")]).ToList();
        var status = r.Total > warnAbove ? "Attention" : "Healthy";
        if (warnAbove < 0) status = r.Total == 0 ? "Info" : "Attention";
        return Fd("purview", n, $"{r.Total:N0}{(r.Truncated ? "+" : "")} {title} in the last {AuditWindowDays} days", status, source, recommended,
            scope: r.Total == 0 ? $"No matching events in {AuditWindowDays} days (also true if the policy or audit is not enabled)." : $"{r.Total:N0} events across {r.ByOp.Count} operations{(r.Truncated ? $"; counting stopped at {AuditRecordCap:N0}" : "")}.",
            impact, next,
            new FindingDetail([M($"Events ({AuditWindowDays}d)", r.Total.ToString("N0"), r.Total > 0 ? "warn" : null), M("Operations", r.ByOp.Count.ToString())],
                [Bd(tableTitle, Top(r.ByOp.ToDictionary(x => x.Key, x => x.Value), 8, null, Nice))],
                rows.Count == 0 ? null : (IReadOnlyList<DetailTable>)[new DetailTable(tableTitle, ["Operation", "Events"], rows, "No user, file or site names are read.")]));
    }

    private async Task<Finding> AlertFinding(int n, string serviceSource, string title, string mkey, CancellationToken ct,
        string recommended, string impact, string next)
    {
        var source = $"Graph · security/alerts_v2 (serviceSource {serviceSource})";
        try
        {
            var a = await Alerts(serviceSource, ct);
            _m[mkey + "Alerts"] = a.Total; if (mkey == "purview-dlp") _m["dlpHigh"] = a.High;
            return Fd("purview", n, $"{a.Total} open {title}; {a.High} high severity", a.High > 0 ? "Critical" : a.Total > 0 ? "Attention" : "Healthy", source, recommended,
                scope: a.Total == 0 ? "No open alerts from this source (also true when the service is not licensed or no policy is active)." : $"{a.Total} open alerts{(a.Truncated ? "+" : "")} in {a.Incidents.Count} incidents; {a.High} high severity, {a.Older30} older than 30 days.",
                impact, next,
                new FindingDetail([M("Open alerts", a.Total.ToString(), a.Total > 0 ? "warn" : "ok"), M("High severity", a.High.ToString(), a.High > 0 ? "bad" : "ok"), M("Linked incidents", a.Incidents.Count.ToString()), M("Older than 30 days", a.Older30.ToString(), a.Older30 > 0 ? "warn" : "ok")],
                    [Bd("Severity", Top(a.BySeverity, 5, k => k switch { "high" => "bad", "medium" => "warn", _ => null }, Nice)), Bd("Status", Top(a.ByStatus, 5, null, Nice)), Bd("Category", Top(a.ByCategory, 6, null, Nice))],
                    null));
        }
        catch (GraphReadException e)
        {
            return Unavail("purview", n, $"{title} unavailable: {FailText(e)}", source, "SecurityAlert.Read.All");
        }
    }

    private async Task<Finding> EDiscoveryFinding(CancellationToken ct)
    {
        const string source = "Graph · security/cases/ediscoveryCases";
        try
        {
            int total = 0, open = 0, old = 0; var status = new Dictionary<string, int>(); var now = clock.GetUtcNow();
            await foreach (var c in graph.PageAsync("/v1.0/security/cases/ediscoveryCases?$select=status,createdDateTime", ct))
            {
                total++;
                var s = Str(c, "status") ?? "unknown"; status[s] = status.GetValueOrDefault(s) + 1;
                if (s is not ("closed" or "closing")) { open++; if (Date(c, "createdDateTime") is { } d && now - d > TimeSpan.FromDays(180)) old++; }
            }
            return Fd("purview", 6, $"{open} active eDiscovery cases of {total}", old > 0 ? "Attention" : total == 0 ? "Info" : "Healthy", source,
                recommended: "Active cases have an owner and a defined end; closed cases release their holds.",
                scope: total == 0 ? "No eDiscovery cases returned." : $"{open} active cases, {old} open for more than 180 days. Case names are not read.",
                impact: "Long-running cases keep legal holds, and the data under them, in place.",
                next: "Review long-open cases with Legal and release holds that are no longer needed.",
                new FindingDetail([M("Cases", total.ToString()), M("Active", open.ToString()), M("Open over 180 days", old.ToString(), old > 0 ? "warn" : "ok")],
                    [Bd("Case status", Top(status, 6, k => k is "closed" ? "ok" : null, Nice))], null));
        }
        catch (GraphReadException e)
        {
            return Unavail("purview", 6, $"eDiscovery cases unavailable: {FailText(e)}", source, "eDiscovery.Read.All");
        }
    }
}
