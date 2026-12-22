using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json;
using HexaControl.Core;
using Microsoft.Extensions.Options;

namespace HexaControl.Connectors.Graph;

/// <summary>
/// Read-only live collection for Entra, Intune and Defender via Microsoft Graph. Everything is aggregated to counts here,
/// so no names or UPNs reach the platform layer or logs. Azure uses ARM and Resource Graph. Purview (labels, audit searches, alerts, eDiscovery) is in GraphPostureSource.Purview.cs.
/// Workload failures are isolated: one missing permission marks that connector as Error and the rest still load.
/// </summary>
public sealed partial class GraphPostureSource(GraphReader graph, ArmReader arm, IOptions<GraphOptions> options, TimeProvider clock, Microsoft.Extensions.Logging.ILogger<GraphPostureSource>? log = null) : ILivePostureSource
{
    public const string EntraConnector = "Microsoft Graph / Entra";
    public const string IntuneConnector = "Intune";
    public const string DefenderConnector = "Defender";
    public const string AzureConnector = "Azure Resource Graph";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private LiveSnapshot? _cached;
    private readonly ConcurrentDictionary<string, byte> _lic = [];   // written by workloads that now run in parallel
    private readonly ConcurrentDictionary<string, int> _m = [];   // counts gathered during one collection, used for conflict rules

    private int _refreshing;

    /// <summary>
    /// Page loads never wait for a full collection once one exists. A fresh snapshot is returned as is. An expired one is returned
    /// straight away while a single background refresh runs. Only the very first call (nothing cached yet) waits.
    /// </summary>
    public async Task<LiveSnapshot> GetSnapshotAsync(CancellationToken ct)
    {
        var ttl = TimeSpan.FromSeconds(Math.Max(0, options.Value.CacheSeconds));
        if (_cached is { } c)
        {
            if (clock.GetUtcNow() - c.CollectedAt >= ttl) StartBackgroundRefresh();
            return c;
        }
        await _gate.WaitAsync(ct);
        try { return _cached ??= await CollectAsync(ct); }
        finally { _gate.Release(); }
    }

    private void StartBackgroundRefresh()
    {
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0) return;   // one refresh at a time
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                await RefreshAsync(cts.Token);
            }
            catch (Exception) { /* keep serving the previous snapshot; the next request tries again */ }
            finally { Volatile.Write(ref _refreshing, 0); }
        });
    }

    public async Task<LiveSnapshot> RefreshAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return _cached = await CollectAsync(ct); }
        finally { _gate.Release(); }
    }

    private async Task<LiveSnapshot> CollectAsync(CancellationToken ct)
    {
        _m.Clear(); _lic.Clear();
        var now = clock.GetUtcNow();
        var workloads = new List<LiveWorkload>();
        var health = new List<ConnectorHealth>();

        async Task<(LiveWorkload? W, ConnectorHealth H)> Run(string connector, Func<Task<LiveWorkload>> collect)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var w = await collect();
                log?.LogInformation("Collected {Connector} in {Ms} ms.", connector, sw.ElapsedMilliseconds);
                return (w, new ConnectorHealth(connector, "Healthy", clock.GetUtcNow(), null));
            }
            catch (GraphReadException e)
            {
                log?.LogWarning("{Connector} failed after {Ms} ms.", connector, sw.ElapsedMilliseconds);
                return (null, new ConnectorHealth(connector, "Error", null, e.Message));
            }
            catch (HttpRequestException e)
            {
                log?.LogWarning("{Connector} failed after {Ms} ms.", connector, sw.ElapsedMilliseconds);
                return (null, new ConnectorHealth(connector, "Error", null, $"Network error: {e.GetType().Name}"));
            }
            catch (Exception e) when (e is Azure.Identity.AuthenticationFailedException or Azure.Identity.CredentialUnavailableException)
            {
                // Message can echo AADSTS text but never the secret; keep only the first line.
                log?.LogWarning("{Connector} failed after {Ms} ms.", connector, sw.ElapsedMilliseconds);
                return (null, new ConnectorHealth(connector, "Error", null, "Authentication failed: " + FirstLine(e.Message)));
            }
        }

        // The five sources are independent, so collect them at the same time instead of one after another.
        // Results are put back in the fixed order so the screens look the same as before.
        var total = System.Diagnostics.Stopwatch.StartNew();
        var results = await Task.WhenAll(
            Run(EntraConnector, () => CollectEntra(ct)),
            Run(IntuneConnector, () => CollectIntune(ct)),
            Run(DefenderConnector, () => CollectDefender(ct)),
            Run(AzureConnector, () => CollectAzure(ct)),
            Run(PurviewConnector, () => CollectPurview(ct)));
        log?.LogInformation("Live collection finished in {Ms} ms.", total.ElapsedMilliseconds);
        foreach (var (w, h) in results)
        {
            if (w is not null) workloads.Add(w);
            health.Add(h);
        }

        string? tenant = null;
        try
        {
            var org = await graph.GetAsync("/v1.0/organization?$select=displayName", ct);
            tenant = org.GetProperty("value")[0].GetProperty("displayName").GetString();
        }
        catch (Exception e) when (e is GraphReadException or HttpRequestException or Azure.Identity.AuthenticationFailedException
                                   or Azure.Identity.CredentialUnavailableException or KeyNotFoundException or InvalidOperationException) { }

        var scopes = workloads.Any(w => w.Workload == "entra") ? await CollectScopes(ct) : null;
        return new LiveSnapshot(tenant, workloads, health, now)
        {
            Conflicts = BuildConflicts(), Readiness = BuildReadiness(), Plan = BuildPlan(), Scopes = scopes,
        };
    }

    /// <summary>Cross-workload rules over live counts. A rule only fires when every workload it needs loaded.</summary>
    private IReadOnlyList<ConflictRow> BuildConflicts()
    {
        var rows = new List<ConflictRow>();
        bool Has(params string[] k) => k.All(_m.ContainsKey);

        if (Has("users", "privilegedNoMfa", "caOk"))
        {
            var ca = _m["caOk"] == 1 ? $"{_m["caEnabled"]} of {_m["caTotal"]} Conditional Access policies enabled" : "Conditional Access state unavailable";
            if (_m["privilegedNoMfa"] > 0)
                rows.Add(new("Privileged access", ca, $"{_m["privilegedNoMfa"]} privileged accounts without MFA", "bad", "Register phishing-resistant MFA, then require it via Conditional Access"));
            if (_m["roleAssignments"] > 0)
                rows.Add(new("Privileged access", $"{_m["roleAssignments"]} directory role assignments", "Permanent vs eligible split unknown", "warn", "Introduce PIM workflow (needs Entra ID P2) and review role holders"));
        }
        if (Has("devices", "nonCompliant", "caOk") && _m["nonCompliant"] > 0)
            rows.Add(new("Compliant-device access", _m["caOk"] == 1 ? $"{_m["caEnabled"]} Conditional Access policies enabled" : "Conditional Access state unavailable",
                $"{_m["nonCompliant"]} of {_m["devices"]} managed devices non-compliant", "warn", "Remediate non-compliant devices before requiring a compliant device"));
        if (Has("devices", "mdeSeen", "mdeOnboarded") && _m["devices"] > _m["mdeOnboarded"])
            rows.Add(new("Endpoint security coverage", $"{_m["devices"]} devices enrolled in Intune, {_m["mdeOnboarded"]} onboarded to Defender",
                $"{_m["devices"] - _m["mdeOnboarded"]} devices without Defender signal", "warn", "Onboard remaining devices before enabling Endpoint DLP or ASR enforcement"));
        if (Has("stale") && _m["stale"] > 0)
            rows.Add(new("Device hygiene", $"{_m["stale"]} devices not synced for over 30 days", "Stale devices distort compliance and coverage numbers", "warn", "Retire or re-sync stale devices"));
        if (Has("inactiveGuests") && _m["inactiveGuests"] > 0)
            rows.Add(new("Guest access", $"{_m["inactiveGuests"]} guest accounts inactive over 90 days", "External access remains with no recent use", "warn", "Run an access review and remove inactive guests"));
        return rows;
    }

    private static string Pct(int part, int whole) => whole == 0 ? "0%" : $"{(int)Math.Round(100.0 * part / whole)}%";

    /// <summary>Readiness validated from licences and live counts. Endpoint DLP readiness and cloud app governance still have no live source and are omitted.</summary>
    private LiveReadiness? BuildReadiness()
    {
        var rows = new List<ReadinessRow>();
        static string Grade(int pct, int ready, int partial) => pct >= ready ? "Ready" : pct >= partial ? "Partial" : "Gap";

        if (_m.TryGetValue("caOk", out var ok) && ok == 1)
        {
            var total = _m["caTotal"]; var on = _m["caEnabled"];
            rows.Add(new("Conditional Access", $"{on} of {total} policies enabled",
                total > 0 && on == total ? "Ready" : on > 0 ? "Partial" : "Gap", "Check exclusions and report-only policies"));
        }
        if (_m.TryGetValue("privilegedNoMfa", out var pn))
            rows.Add(new("Privileged account MFA", pn == 0 ? "All privileged accounts registered" : $"{pn} privileged accounts without MFA",
                pn == 0 ? "Ready" : "Gap", "Register phishing-resistant MFA for privileged roles"));
        if (_m.TryGetValue("mdeSeen", out var seen) && _m.TryGetValue("devices", out var dev))
        {
            var pct = dev == 0 ? 0 : (int)Math.Round(100.0 * _m["mdeOnboarded"] / dev);
            rows.Add(new("Defender endpoint signal", $"{_m["mdeOnboarded"]} of {dev} Intune devices onboarded ({pct}%)",
                Grade(pct, 95, 50), "Onboard remaining devices"));
        }
        if (_m.TryGetValue("devices", out var d2) && _m.TryGetValue("nonCompliant", out var nc))
            rows.Add(new("Intune device compliance", $"{Pct(d2 - nc, d2)} of {d2} devices not flagged non-compliant",
                Grade(d2 == 0 ? 0 : 100 * (d2 - nc) / d2, 95, 80), "Remediate non-compliant devices"));
        if (_m.TryGetValue("labels", out var lbl))
            rows.Add(new("Sensitivity labels", lbl > 0 ? $"{lbl} labels available" : "No active sensitivity labels",
                lbl > 0 ? "Ready" : "Gap", "Create and publish a baseline label set before auto-labelling or label-based DLP"));
        if (_lic.Count > 0)
        {
            rows.Add(new("Licence: Entra ID P2 (PIM)", _lic.ContainsKey("AAD_PREMIUM_P2") ? "Licensed" : "Not found in subscribed SKUs",
                _lic.ContainsKey("AAD_PREMIUM_P2") ? "Ready" : "Gap", "Assign Entra ID P2 to privileged-role holders"));
            rows.Add(new("Licence: Intune", _lic.ContainsKey("INTUNE_A") ? "Licensed" : "Not found in subscribed SKUs",
                _lic.ContainsKey("INTUNE_A") ? "Ready" : "Gap", "Assign Intune licences"));
            rows.Add(new("Licence: Defender for Endpoint", _lic.ContainsKey("WINDEFATP") ? "Licensed" : "Not found in subscribed SKUs",
                _lic.ContainsKey("WINDEFATP") ? "Ready" : "Gap", "Assign Defender for Endpoint licences"));
        }
        if (rows.Count == 0) return null;
        var ready = rows.Count(r => r.Readiness == "Ready");
        var gaps = rows.Count(r => r.Readiness != "Ready");
        return new LiveReadiness(rows, new ReadinessCounters((int)Math.Round(100.0 * ready / rows.Count), gaps, BuildConflicts().Count));
    }

    /// <summary>Backlog from live findings. Effort and bucket are estimates (bucket rules are unapproved placeholders).</summary>
    private IReadOnlyList<PlanItem> BuildPlan()
    {
        var items = new List<(string Title, string Risk, string Effort, string Status, string Bucket)>();
        int G(string k) => _m.GetValueOrDefault(k);
        if (G("privilegedNoMfa") > 0) items.Add(($"Phishing-resistant MFA for {G("privilegedNoMfa")} privileged accounts", "Critical", "3–5 days", "Ready", "Do Now"));
        if (G("highIncidents") > 0) items.Add(($"Triage {G("highIncidents")} high-severity Defender incidents", "Critical", "1–2 days", "Ready", "Do Now"));
        if (_m.ContainsKey("caOk") && G("caOk") == 1 && G("caEnabled") < G("caTotal"))
            items.Add(($"Review {G("caTotal") - G("caEnabled")} Conditional Access policies that are not enforced", "High", "2–3 days", "Ready", "Do Now"));
        if (G("nonCompliant") > 0) items.Add(($"Remediate {G("nonCompliant")} non-compliant devices", "High", "1 week", "Ready", "30 days"));
        if (_m.ContainsKey("mdeOnboarded") && G("devices") > G("mdeOnboarded"))
            items.Add(($"Onboard {G("devices") - G("mdeOnboarded")} devices to Defender for Endpoint", "High", "1–2 weeks", "Prerequisites", "30 days"));
        if (G("roleAssignments") > 0) items.Add(($"Introduce PIM for {G("roleAssignments")} directory role assignments", "High", "1–2 weeks", "Design", "60 days"));
        if (G("incidents") > 0 && G("highIncidents") == 0) items.Add(($"Triage {G("incidents")} open Defender incidents", "Medium", "2–3 days", "Ready", "30 days"));
        if (G("dlpHigh") > 0) items.Add(($"Triage {G("dlpHigh")} high-severity Purview DLP alerts", "High", "1–2 days", "Ready", "Do Now"));
        if (G("sharingEvents") > 0) items.Add(($"Review {G("sharingEvents")} external-sharing events from the last 7 days", "Medium", "2–3 days", "Ready", "30 days"));
        if (G("stale") > 0) items.Add(($"Retire or re-sync {G("stale")} stale devices", "Medium", "2–3 days", "Ready", "60 days"));
        if (G("inactiveGuests") > 0) items.Add(($"Access review for {G("inactiveGuests")} inactive guests", "Medium", "3–5 days", "Ready", "90 days"));
        return items.Select((x, i) => new PlanItem(i + 1, x.Title, x.Risk, x.Risk is "Critical" or "High" ? "bad" : "warn", x.Effort, x.Status, x.Bucket)).ToList();
    }

    /// <summary>User counts for the advisor scopes. Device splits stay null because there is no user-to-device mapping yet.</summary>
    private async Task<IReadOnlyList<ScopeOption>?> CollectScopes(CancellationToken ct)
    {
        try
        {
            var all = (await graph.GetAsync("/v1.0/users/$count?$filter=userType eq 'Member' and accountEnabled eq true", ct)).GetInt32();
            var list = new List<ScopeOption>();
            foreach (var (id, label) in new[] { ("finance", "Finance users"), ("pilot", "Pilot group") })
            {
                int? n = null;
                int? ready = null, remediate = null;
                if (options.Value.ScopeGroups.TryGetValue(id, out var group) && !string.IsNullOrWhiteSpace(group))
                {
                    try
                    {
                        var g = await graph.GetAsync($"/v1.0/groups?$filter=displayName eq '{group.Replace("'", "''")}'&$select=id&$top=1", ct);
                        if (g.GetProperty("value").GetArrayLength() > 0)
                        {
                            var gid = g.GetProperty("value")[0].GetProperty("id").GetString();
                            n = (await graph.GetAsync($"/v1.0/groups/{gid}/transitiveMembers/microsoft.graph.user/$count", ct)).GetInt32();
                            (ready, remediate) = await GroupDeviceSplit(gid!, n.Value, ct);
                        }
                    }
                    catch (GraphReadException) { }
                }
                list.Add(n is { } c ? new ScopeOption(id, $"{label} · {c} (live)", c, ready, remediate)
                                    : new ScopeOption(id, $"{label} · not configured (set Graph:ScopeGroups:{id})", 0, null, null));
            }
            // Whole tenant: Intune totals already counted, so no extra Graph calls.
            int? allReady = _m.TryGetValue("compliant", out var cmp) ? cmp : null;
            int? allFix = _m.TryGetValue("devices", out var dv) && allReady is { } r ? dv - r : null;
            list.Add(new ScopeOption("all", $"All enabled members · {all:N0} (live)", all, allReady, allFix));
            return list;
        }
        catch (Exception e) when (e is GraphReadException or InvalidOperationException or FormatException) { return null; }
    }

    private const int MaxUsersForDeviceSplit = 300;

    /// <summary>
    /// Intune devices of a group's users, split into compliant ("ready") and everything else. One Graph call per user,
    /// so it is skipped (null, shown as "not measured") for groups above <see cref="MaxUsersForDeviceSplit"/> users.
    /// </summary>
    private async Task<(int? Ready, int? Remediate)> GroupDeviceSplit(string groupId, int users, CancellationToken ct)
    {
        if (users == 0 || users > MaxUsersForDeviceSplit) return (null, null);
        try
        {
            int ready = 0, other = 0;
            await foreach (var u in graph.PageAsync($"/v1.0/groups/{groupId}/transitiveMembers/microsoft.graph.user?$select=id&$top=999", ct))
            {
                if (Str(u, "id") is not { } uid) continue;
                await foreach (var d in graph.PageAsync($"/v1.0/users/{uid}/managedDevices?$select=complianceState&$top=100", ct))
                {
                    if (Str(d, "complianceState") == "compliant") ready++; else other++;
                }
            }
            return (ready, other);
        }
        catch (GraphReadException) { return (null, null); }
    }

    private async Task<JsonElement> Hunt(string kql, CancellationToken ct)
    {
        var res = await graph.QueryAsync("/v1.0/security/runHuntingQuery", JsonSerializer.Serialize(new { Query = kql }), ct);
        var rows = res.GetProperty("results");
        return rows.GetArrayLength() > 0 ? rows[0] : default;
    }

    private async Task<JsonElement> Arg(List<string> subs, string kql, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { subscriptions = subs, query = kql, options = new { resultFormat = "objectArray" } });
        var res = await arm.QueryAsync("/providers/Microsoft.ResourceGraph/resources?api-version=2022-10-01", body, ct);
        var data = res.GetProperty("data");
        return data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0 ? data[0] : default;
    }

    // ---- JSON helpers ----
    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Str(e, name) is { } s && DateTimeOffset.TryParse(s, out var d) ? d : null;

    private static DateTimeOffset? LastSignIn(JsonElement user)
    {
        if (!user.TryGetProperty("signInActivity", out var sia) || sia.ValueKind != JsonValueKind.Object) return null;
        var a = Date(sia, "lastSuccessfulSignInDateTime");
        var b = Date(sia, "lastSignInDateTime");
        return a is null ? b : b is null ? a : a > b ? a : b;
    }

    private static string FirstLine(string s) => s.Split('\n')[0].Trim();
}
