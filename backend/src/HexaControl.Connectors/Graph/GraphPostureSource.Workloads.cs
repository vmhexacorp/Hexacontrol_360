using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HexaControl.Core;

namespace HexaControl.Connectors.Graph;

// Per-workload collection. Each collector returns the one-line facts (card + advisor context) and the richer drill-down
// findings built from the same data. Detail is aggregate only: counts, age buckets, policy / control / role names. No UPNs,
// user names or device names ever leave this file (NFR-06). Individual-account lists are a deliberate follow-up decision.
public sealed partial class GraphPostureSource
{
    private const string PermissionsHint = "Grant the read permission listed in docs/GRAPH_PERMISSIONS.md, then refresh.";

    // ---- Entra ----
    private async Task<LiveWorkload> CollectEntra(CancellationToken ct)
    {
        int users = 0, mfa = 0, privileged = 0, privilegedNoMfa = 0, passwordless = 0, privPasswordless = 0;
        var methods = new Dictionary<string, int>();
        await foreach (var r in graph.PageAsync("/v1.0/reports/authenticationMethods/userRegistrationDetails?$select=isMfaRegistered,isAdmin,isPasswordlessCapable,methodsRegistered&$top=999", ct))
        {
            users++;
            var isMfa = Bool(r, "isMfaRegistered");
            var isAdmin = Bool(r, "isAdmin");
            var isPl = Bool(r, "isPasswordlessCapable");
            if (isMfa) mfa++;
            if (isPl) passwordless++;
            if (isAdmin) { privileged++; if (!isMfa) privilegedNoMfa++; if (isPl) privPasswordless++; }
            if (r.TryGetProperty("methodsRegistered", out var ms) && ms.ValueKind == JsonValueKind.Array)
                foreach (var m in ms.EnumerateArray())
                    if (m.GetString() is { Length: > 0 } name) methods[name] = methods.GetValueOrDefault(name) + 1;
        }

        // Secondary calls are isolated: a failure here drops one finding instead of the whole Entra workload.
        int caTotal = 0, caEnabled = 0, caReportOnly = 0, caDisabled = 0, caBlock = 0, caMfa = 0, caDevice = 0; var caOk = true;
        var caRows = new List<IReadOnlyList<string>>();
        try
        {
            await foreach (var p in graph.PageAsync("/v1.0/identity/conditionalAccess/policies?$select=displayName,state,conditions,grantControls", ct))
            {
                caTotal++;
                var state = Str(p, "state");
                if (state == "enabled") caEnabled++;
                else if (state == "enabledForReportingButNotEnforced") caReportOnly++;
                else caDisabled++;
                var grants = new List<string>();
                if (p.TryGetProperty("grantControls", out var gc) && gc.ValueKind == JsonValueKind.Object)
                {
                    if (gc.TryGetProperty("builtInControls", out var bc) && bc.ValueKind == JsonValueKind.Array)
                        foreach (var c in bc.EnumerateArray()) if (c.GetString() is { } s) grants.Add(Nice(s));
                    if (gc.TryGetProperty("authenticationStrength", out var asx) && asx.ValueKind == JsonValueKind.Object && Str(asx, "displayName") is { } an)
                        grants.Add($"Auth strength: {an}");
                }
                if (grants.Contains("Block")) caBlock++;
                if (grants.Any(g => g.StartsWith("Mfa", StringComparison.OrdinalIgnoreCase) || g.StartsWith("Auth strength"))) caMfa++;
                if (grants.Any(g => g.StartsWith("Compliant", StringComparison.OrdinalIgnoreCase))) caDevice++;
                var target = "Selected users";
                if (p.TryGetProperty("conditions", out var cond) && cond.ValueKind == JsonValueKind.Object
                    && cond.TryGetProperty("users", out var cu) && cu.ValueKind == JsonValueKind.Object
                    && cu.TryGetProperty("includeUsers", out var iu) && iu.ValueKind == JsonValueKind.Array
                    && iu.EnumerateArray().Any(x => x.GetString() == "All")) target = "All users";
                if (caRows.Count < 25)
                    caRows.Add([Str(p, "displayName") ?? "(unnamed policy)", StateLabel(state), grants.Count == 0 ? "None set" : string.Join(", ", grants), target]);
            }
        }
        catch (GraphReadException) { caOk = false; }

        var roleAssignments = 0; var rolesOk = true;
        var byRoleId = new Dictionary<string, int>(); var principals = new HashSet<string>();
        try
        {
            await foreach (var a in graph.PageAsync("/v1.0/roleManagement/directory/roleAssignments?$select=id,roleDefinitionId,principalId", ct))
            {
                roleAssignments++;
                if (Str(a, "roleDefinitionId") is { } rid) byRoleId[rid] = byRoleId.GetValueOrDefault(rid) + 1;
                if (Str(a, "principalId") is { } pid) principals.Add(pid);
            }
        }
        catch (GraphReadException) { rolesOk = false; }

        var roleNames = new Dictionary<string, (string Name, bool Privileged)>();
        if (rolesOk && byRoleId.Count > 0)
        {
            try
            {
                await foreach (var d in graph.PageAsync("/v1.0/roleManagement/directory/roleDefinitions?$select=id,displayName,isPrivileged", ct))
                    if (Str(d, "id") is { } id) roleNames[id] = (Str(d, "displayName") ?? "Unnamed role", Bool(d, "isPrivileged"));
            }
            catch (GraphReadException) { /* roles are then shown by id */ }
        }

        try
        {
            await foreach (var sku in graph.PageAsync("/v1.0/subscribedSkus?$select=servicePlans,capabilityStatus", ct))
            {
                if (Str(sku, "capabilityStatus") != "Enabled" || !sku.TryGetProperty("servicePlans", out var plans)) continue;
                foreach (var sp in plans.EnumerateArray())
                    if (Str(sp, "provisioningStatus") == "Success" && Str(sp, "servicePlanName") is { } n) _lic.TryAdd(n, 0);
            }
        }
        catch (GraphReadException) { /* licence rows are simply omitted */ }

        var cutoff = clock.GetUtcNow().AddDays(-90);
        var now = clock.GetUtcNow();
        int guests = 0, inactiveGuests = 0, g30 = 0, g90 = 0, gOver = 0, gNever = 0;
        await foreach (var g in graph.PageAsync("/v1.0/users?$filter=userType eq 'Guest'&$select=createdDateTime,signInActivity&$top=999", ct))
        {
            guests++;
            var signIn = LastSignIn(g);
            var last = signIn ?? Date(g, "createdDateTime");
            if (last is null || last < cutoff) inactiveGuests++;
            if (signIn is null) gNever++;
            else if (now - signIn.Value <= TimeSpan.FromDays(30)) g30++;
            else if (now - signIn.Value <= TimeSpan.FromDays(90)) g90++;
            else gOver++;
        }

        _m["users"] = users; _m["privilegedNoMfa"] = privilegedNoMfa; _m["caOk"] = caOk ? 1 : 0; _m["caTotal"] = caTotal;
        _m["caEnabled"] = caEnabled; _m["roleAssignments"] = rolesOk ? roleAssignments : -1; _m["inactiveGuests"] = inactiveGuests;
        var mfaPct = users == 0 ? 0 : (int)Math.Round(100.0 * mfa / users);
        var improvements = (privilegedNoMfa > 0 ? 1 : 0) + (caOk && caEnabled == 0 ? 1 : 0) + (rolesOk && roleAssignments > 0 ? 1 : 0) + (inactiveGuests > 0 ? 1 : 0) + (mfaPct < 100 ? 1 : 0);
        List<Priority> prio = privilegedNoMfa > 0
            ? [new Priority("Privileged identity protection", $"{privilegedNoMfa} privileged accounts without MFA registration", "Critical")]
            : [];

        var f = new List<Finding>();
        f.Add(Fd("entra", 1,
            $"{mfaPct}% MFA registration across {users:N0} users; {privilegedNoMfa} of {privileged} privileged accounts without MFA",
            privilegedNoMfa > 0 ? "Critical" : mfaPct < 100 ? "Attention" : "Healthy",
            "Graph · reports/authenticationMethods/userRegistrationDetails",
            recommended: "100% of users registered for MFA; privileged roles use phishing-resistant methods (FIDO2, Windows Hello, certificate).",
            scope: $"{users - mfa:N0} users not registered; {privilegedNoMfa} of {privileged} privileged accounts without MFA.",
            impact: "Privileged accounts without MFA are the most common path to tenant takeover.",
            next: privilegedNoMfa > 0 ? "Register phishing-resistant MFA for the privileged accounts first, then enforce it with Conditional Access." : "Close the remaining registration gap with a registration campaign.",
            new FindingDetail(
                [M("Users", users.ToString("N0")), M("MFA registered", $"{mfaPct}%", mfaPct >= 90 ? "ok" : "warn"),
                 M("Privileged accounts", privileged.ToString("N0")), M("Privileged without MFA", privilegedNoMfa.ToString("N0"), privilegedNoMfa > 0 ? "bad" : "ok"),
                 M("Passwordless capable", Pct(passwordless, users))],
                [Bd("MFA registration", [("Registered", mfa, "ok"), ("Not registered", users - mfa, "bad")]),
                 Bd("Privileged accounts", [("MFA registered", privileged - privilegedNoMfa, "ok"), ("No MFA", privilegedNoMfa, "bad")],
                    privileged > 0 ? $"{privPasswordless} of {privileged} privileged accounts are passwordless capable." : null),
                 Bd("Registered methods", Top(methods, 8, null, Nice), "Counts methods per user; a user can have several.")],
                null)));

        f.Add(caOk
            ? Fd("entra", 2, $"{caEnabled} of {caTotal} Conditional Access policies enabled",
                caTotal == 0 || caEnabled == 0 ? "Critical" : caEnabled < caTotal ? "Attention" : "Healthy",
                "Graph · identity/conditionalAccess/policies",
                recommended: "Baseline policies enforced: MFA for all users and admins, block legacy authentication, compliant device for sensitive apps.",
                scope: caTotal == 0 ? "No Conditional Access policies exist." : $"{caTotal - caEnabled} of {caTotal} policies are not enforcing ({caReportOnly} report-only, {caDisabled} disabled).",
                impact: "Policies that are off or report-only do not block anything, so access decisions rely on passwords alone.",
                next: "Review each non-enforced policy, check exclusions, and move proven report-only policies to enabled.",
                new FindingDetail(
                    [M("Policies", caTotal.ToString()), M("Enforced", caEnabled.ToString(), caEnabled == caTotal && caTotal > 0 ? "ok" : "warn"),
                     M("Require MFA", caMfa.ToString()), M("Block access", caBlock.ToString()), M("Require compliant device", caDevice.ToString())],
                    [Bd("Policy state", [("Enabled", caEnabled, "ok"), ("Report-only", caReportOnly, "warn"), ("Disabled", caDisabled, "bad")])],
                    caRows.Count == 0 ? null : (IReadOnlyList<DetailTable>)[new DetailTable("Policies", ["Policy", "State", "Grant controls", "Applies to"], caRows,
                        caTotal > caRows.Count ? $"Showing {caRows.Count} of {caTotal} policies." : null)]))
            : Unavail("entra", 2, "Conditional Access policies unavailable right now (Graph error, retried)", "Graph · identity/conditionalAccess/policies", "Policy.Read.All"));

        f.Add(rolesOk
            ? Fd("entra", 3, $"{roleAssignments} directory role assignments to review (permanent vs eligible split needs Entra ID P2)",
                roleAssignments > 0 ? "Attention" : "Healthy",
                "Graph · roleManagement/directory/roleAssignments",
                recommended: "Standing privileged access is minimal; roles are eligible through PIM with approval and time limits.",
                scope: $"{roleAssignments} assignments across {principals.Count} principals and {byRoleId.Count} roles.",
                impact: "Permanent assignments keep privileged access open all day, every day, for every holder.",
                next: "Review role holders, remove unused assignments, and move the rest to PIM-eligible (needs Entra ID P2).",
                new FindingDetail(
                    [M("Assignments", roleAssignments.ToString("N0")), M("Principals", principals.Count.ToString("N0")), M("Distinct roles", byRoleId.Count.ToString()),
                     M("Privileged-role assignments", roleNames.Count == 0 ? "n/a" : byRoleId.Where(x => roleNames.TryGetValue(x.Key, out var rn) && rn.Privileged).Sum(x => x.Value).ToString("N0"), "warn")],
                    [Bd("Assignments by role", Top(byRoleId.ToDictionary(x => roleNames.TryGetValue(x.Key, out var rn) ? rn.Name : $"Role {x.Key[..Math.Min(8, x.Key.Length)]}", x => x.Value), 10, null),
                        "Permanent vs eligible split needs Entra ID P2 (PIM).")],
                    null))
            : Unavail("entra", 3, "Directory role assignments unavailable right now (Graph error)", "Graph · roleManagement/directory/roleAssignments", "RoleManagement.Read.Directory"));

        f.Add(Fd("entra", 4, $"{inactiveGuests} of {guests} guest accounts inactive over 90 days",
            inactiveGuests > 0 ? "Attention" : "Healthy",
            "Graph · users (userType eq Guest) with signInActivity",
            recommended: "Guests are reviewed on a schedule and removed when inactive; access is time-boxed.",
            scope: $"{inactiveGuests} of {guests} guests have no sign-in in 90 days.",
            impact: "Dormant external accounts keep access to shared data with nobody watching.",
            next: "Run an access review for inactive guests and remove those with no business need.",
            new FindingDetail(
                [M("Guests", guests.ToString("N0")), M("Inactive over 90 days", inactiveGuests.ToString("N0"), inactiveGuests > 0 ? "warn" : "ok")],
                [Bd("Last sign-in", [("Within 30 days", g30, "ok"), ("31 to 90 days", g90, null), ("Over 90 days", gOver, "warn"), ("No sign-in recorded", gNever, "bad")])],
                null)));

        return new LiveWorkload("entra", mfaPct, improvements, f.Select(x => x.CurrentState).ToList(), prio) { Findings = f };
    }

    // ---- Intune ----
    private async Task<LiveWorkload> CollectIntune(CancellationToken ct)
    {
        int total = 0, compliant = 0, nonCompliant = 0, stale = 0, encrypted = 0, s30 = 0, s60 = 0, s90 = 0, sNever = 0, sFresh = 0;
        var staleCutoff = clock.GetUtcNow().AddDays(-30);
        var now = clock.GetUtcNow();
        var states = new Dictionary<string, int>();
        var owners = new Dictionary<string, int>();
        var os = new Dictionary<string, (int Devices, int NonCompliant, int Encrypted, int Stale)>();
        await foreach (var d in graph.PageAsync("/v1.0/deviceManagement/managedDevices?$select=complianceState,lastSyncDateTime,isEncrypted,operatingSystem,managedDeviceOwnerType&$top=999", ct))
        {
            total++;
            var state = Str(d, "complianceState");
            if (state == "compliant") compliant++;
            else if (state == "noncompliant") nonCompliant++;
            var isEnc = Bool(d, "isEncrypted");
            if (isEnc) encrypted++;
            var sync = Date(d, "lastSyncDateTime");
            var isStale = sync is { } t && t < staleCutoff;
            if (isStale) stale++;
            if (sync is null) sNever++;
            else if (!isStale) sFresh++;
            else if (now - sync.Value <= TimeSpan.FromDays(60)) s30++;
            else if (now - sync.Value <= TimeSpan.FromDays(90)) s60++;
            else s90++;
            states[state ?? "unknown"] = states.GetValueOrDefault(state ?? "unknown") + 1;
            var owner = Str(d, "managedDeviceOwnerType") ?? "unknown";
            owners[owner] = owners.GetValueOrDefault(owner) + 1;
            var key = Str(d, "operatingSystem") ?? "Unknown";
            var cur = os.GetValueOrDefault(key);
            os[key] = (cur.Devices + 1, cur.NonCompliant + (state == "noncompliant" ? 1 : 0), cur.Encrypted + (isEnc ? 1 : 0), cur.Stale + (isStale ? 1 : 0));
        }

        _m["devices"] = total; _m["nonCompliant"] = nonCompliant; _m["stale"] = stale; _m["compliant"] = compliant;
        var compliantPct = total == 0 ? 0 : (int)Math.Round(100.0 * compliant / total);
        var encPct = total == 0 ? 0 : (int)Math.Round(100.0 * encrypted / total);
        var improvements = (nonCompliant > 0 ? 1 : 0) + (stale > 0 ? 1 : 0) + (encPct < 100 ? 1 : 0);
        List<Priority> prio = nonCompliant > 0
            ? [new Priority("Device compliance", $"{nonCompliant} managed devices non-compliant", "High")]
            : [];

        var osTable = os.OrderByDescending(x => x.Value.Devices).Take(10)
            .Select(x => (IReadOnlyList<string>)[x.Key, x.Value.Devices.ToString("N0"), x.Value.NonCompliant.ToString("N0"),
                Pct(x.Value.Encrypted, x.Value.Devices), x.Value.Stale.ToString("N0")]).ToList();
        var osDetail = osTable.Count == 0 ? null : new DetailTable("By operating system", ["OS", "Devices", "Non-compliant", "Encrypted", "Stale (30d+)"], osTable);
        string? Tone(string k) => k switch { "compliant" => "ok", "noncompliant" or "error" or "conflict" => "bad", _ => "warn" };
        var none = total == 0 ? "No managed devices were returned by Intune." : null;

        var f = new List<Finding>
        {
            Fd("intune", 1, $"{total:N0} devices enrolled; {nonCompliant} currently non-compliant",
                total == 0 ? "Info" : nonCompliant > 0 ? "Attention" : "Healthy", "Graph · deviceManagement/managedDevices",
                recommended: "Every managed device meets its compliance policy before it is allowed to reach corporate data.",
                scope: none ?? $"{nonCompliant} of {total:N0} devices non-compliant; {total - compliant - nonCompliant} in another state (grace period, unknown, not evaluated).",
                impact: "Non-compliant devices weaken any Conditional Access rule that relies on device compliance.",
                next: nonCompliant > 0 ? "Remediate non-compliant devices (check which compliance rule fails) before requiring a compliant device." : "Keep compliance policies current as new OS versions ship.",
                new FindingDetail(
                    [M("Enrolled", total.ToString("N0")), M("Compliant", $"{compliantPct}%", compliantPct >= 95 ? "ok" : "warn"), M("Non-compliant", nonCompliant.ToString("N0"), nonCompliant > 0 ? "bad" : "ok")],
                    [Bd("Compliance state", Top(states, 8, Tone, Nice)), Bd("Ownership", Top(owners, 5, null, Nice))],
                    osDetail is null ? null : (IReadOnlyList<DetailTable>)[osDetail])),
            Fd("intune", 2, $"{encPct}% of devices report disk encryption",
                total == 0 ? "Info" : encPct < 100 ? "Attention" : "Healthy", "Graph · deviceManagement/managedDevices (isEncrypted)",
                recommended: "100% of Windows and macOS devices encrypted (BitLocker / FileVault), enforced by an Intune policy.",
                scope: none ?? $"{total - encrypted:N0} of {total:N0} devices do not report encryption.",
                impact: "A lost or stolen unencrypted device exposes every file on it.",
                next: "Deploy or fix the disk-encryption policy and review devices that fail to report status.",
                new FindingDetail(
                    [M("Encrypted", $"{encPct}%", encPct >= 95 ? "ok" : "warn"), M("Not encrypted", (total - encrypted).ToString("N0"), total - encrypted > 0 ? "bad" : "ok")],
                    [Bd("Encryption", [("Encrypted", encrypted, "ok"), ("Not reporting encryption", total - encrypted, "bad")]),
                     Bd("Not encrypted by OS", os.Where(x => x.Value.Devices - x.Value.Encrypted > 0).ToDictionary(x => x.Key, x => x.Value.Devices - x.Value.Encrypted).Pipe(d => Top(d, 6, _ => "bad")),
                        "Mobile platforms often report encryption differently; check before acting.")],
                    null)),
            Fd("intune", 3, $"{stale} devices not synced for over 30 days",
                total == 0 ? "Info" : stale > 0 ? "Attention" : "Healthy", "Graph · deviceManagement/managedDevices (lastSyncDateTime)",
                recommended: "Devices check in at least every 30 days; retired or lost devices are removed from management.",
                scope: none ?? $"{stale} of {total:N0} devices have not checked in for 30 days or more.",
                impact: "Stale devices carry out-of-date compliance state and skew coverage numbers.",
                next: "Re-sync or retire stale devices; confirm owners of the oldest ones.",
                new FindingDetail(
                    [M("Stale", stale.ToString("N0"), stale > 0 ? "warn" : "ok"), M("Synced in 30 days", sFresh.ToString("N0"), "ok")],
                    [Bd("Last check-in", [("Within 30 days", sFresh, "ok"), ("31 to 60 days", s30, "warn"), ("61 to 90 days", s60, "warn"), ("Over 90 days", s90, "bad"), ("Never reported", sNever, "bad")])],
                    null)),
        };
        return new LiveWorkload("intune", compliantPct, improvements, f.Select(x => x.CurrentState).ToList(), prio) { Findings = f };
    }

    // ---- Defender ----
    private async Task<LiveWorkload> CollectDefender(CancellationToken ct)
    {
        int open = 0, high = 0, a1 = 0, a7 = 0, a30 = 0, aOld = 0;
        var now = clock.GetUtcNow();
        var sev = new Dictionary<string, int>(); var status = new Dictionary<string, int>(); var cls = new Dictionary<string, int>();
        await foreach (var i in graph.PageAsync("/v1.0/security/incidents?$top=50", ct))
        {
            if (Str(i, "status") == "resolved") continue;
            open++;
            var s = Str(i, "severity") ?? "unknown";
            if (s == "high") high++;
            sev[s] = sev.GetValueOrDefault(s) + 1;
            var st = Str(i, "status") ?? "unknown";
            status[st] = status.GetValueOrDefault(st) + 1;
            var c = Str(i, "classification") ?? "unknown";
            cls[c] = cls.GetValueOrDefault(c) + 1;
            if (Date(i, "createdDateTime") is { } created)
            {
                var age = now - created;
                if (age <= TimeSpan.FromDays(1)) a1++; else if (age <= TimeSpan.FromDays(7)) a7++; else if (age <= TimeSpan.FromDays(30)) a30++; else aOld++;
            }
        }

        var f = new List<Finding>();
        f.Add(Fd("defender", 1, $"{open} open XDR incidents; {high} high severity", high > 0 ? "Critical" : open > 0 ? "Attention" : "Healthy",
            "Graph · security/incidents",
            recommended: "No high-severity incident open longer than a day; every incident has an owner and a classification.",
            scope: open == 0 ? "No open incidents." : $"{open} open incidents, {high} high severity, {aOld} older than 30 days.",
            impact: "Open incidents are attacker activity or exposure that nobody has closed.",
            next: high > 0 ? "Triage the high-severity incidents first in the Defender portal." : open > 0 ? "Assign owners and classify the open incidents." : "Keep triage cadence in place.",
            new FindingDetail(
                [M("Open incidents", open.ToString()), M("High severity", high.ToString(), high > 0 ? "bad" : "ok"), M("Older than 30 days", aOld.ToString(), aOld > 0 ? "warn" : "ok")],
                [Bd("Severity", Top(sev, 5, k => k switch { "high" => "bad", "medium" => "warn", _ => null }, Nice)),
                 Bd("Status", Top(status, 5, null, Nice)),
                 Bd("Age", [("Last 24 hours", a1, null), ("1 to 7 days", a7, null), ("7 to 30 days", a30, "warn"), ("Over 30 days", aOld, "bad")]),
                 Bd("Classification", Top(cls, 5, null, Nice))],
                null)));

        int? scorePct = null;
        try
        {
            var ss = await graph.GetAsync("/v1.0/security/secureScores?$top=1", ct);
            var first = ss.GetProperty("value")[0];
            var cur = first.GetProperty("currentScore").GetDouble();
            var max = first.GetProperty("maxScore").GetDouble();
            scorePct = max > 0 ? (int)Math.Round(100 * cur / max) : null;

            var peers = new List<DetailMetric>();
            if (first.TryGetProperty("averageComparativeScores", out var acs) && acs.ValueKind == JsonValueKind.Array)
                foreach (var a in acs.EnumerateArray())
                    if (Str(a, "basis") is { } basis && a.TryGetProperty("averageScore", out var av) && av.ValueKind == JsonValueKind.Number)
                        peers.Add(M(basis switch { "AllTenants" => "Average of all tenants", "TotalSeats" => "Average at your size", "IndustryTypes" => "Average in your industry", _ => Nice(basis) }, av.GetDouble().ToString("0.#")));

            var have = new Dictionary<string, double>();
            if (first.TryGetProperty("controlScores", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var c in cs.EnumerateArray())
                    if (Str(c, "controlName") is { } cn && c.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number) have[cn] = sc.GetDouble();

            var actions = new List<(string Title, string Category, double Gain, double Max, string Cost, string Impact)>();
            var gapByCategory = new Dictionary<string, int>();
            try
            {
                await foreach (var p in graph.PageAsync("/v1.0/security/secureScoreControlProfiles", ct))
                {
                    if (Bool(p, "deprecated") || Str(p, "id") is not { } id || !p.TryGetProperty("maxScore", out var mx) || mx.ValueKind != JsonValueKind.Number) continue;
                    var mxv = mx.GetDouble();
                    var gap = mxv - have.GetValueOrDefault(id);
                    if (gap <= 0) continue;
                    var cat = Str(p, "controlCategory") ?? Str(p, "service") ?? "Other";
                    gapByCategory[cat] = gapByCategory.GetValueOrDefault(cat) + (int)Math.Round(gap);
                    actions.Add((Str(p, "title") ?? id, cat, gap, mxv, Nice(Str(p, "implementationCost") ?? "unknown"), Nice(Str(p, "userImpact") ?? "unknown")));
                }
            }
            catch (GraphReadException) { /* recommended actions are simply omitted */ }

            var top = actions.OrderByDescending(x => x.Gain).Take(10)
                .Select(x => (IReadOnlyList<string>)[x.Title, x.Category, $"+{x.Gain:0.#}", x.Cost, x.Impact]).ToList();
            f.Add(Fd("defender", 2, $"Microsoft Secure Score {cur:0.#} of {max:0.#}", scorePct is >= 100 ? "Healthy" : "Attention",
                "Graph · security/secureScores and secureScoreControlProfiles",
                recommended: "Close the highest-value improvement actions first; track the trend against similar organisations.",
                scope: actions.Count == 0 ? $"Score is {scorePct}% of the maximum." : $"{actions.Count} improvement actions available worth {actions.Sum(x => x.Gain):0.#} points.",
                impact: "Secure Score is Microsoft's own measure of how many recommended controls are in place.",
                next: "Work through the actions below, starting with high points and low implementation cost.",
                new FindingDetail(
                    [M("Current", cur.ToString("0.#")), M("Maximum", max.ToString("0.#")), M("Score", scorePct is null ? "n/a" : $"{scorePct}%", scorePct >= 70 ? "ok" : "warn"), .. peers],
                    [Bd("Points still available, by category", Top(gapByCategory, 6, null))],
                    top.Count == 0 ? null : (IReadOnlyList<DetailTable>)[new DetailTable("Top improvement actions", ["Action", "Category", "Points", "Effort", "User impact"], top)])));
        }
        catch (Exception e) when (e is GraphReadException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            f.Add(Unavail("defender", 2, "Secure Score unavailable (needs SecurityEvents.Read.All)", "Graph · security/secureScores", "SecurityEvents.Read.All"));
        }

        // Advanced Hunting (read-only KQL via POST). Needs ThreatHunting.Read.All; failure only drops these facts.
        var coverageGap = 0;
        try
        {
            var onb = await Hunt("DeviceInfo | where Timestamp > ago(7d) | summarize arg_max(Timestamp, OnboardingStatus) by DeviceId | summarize Total=count(), Onboarded=countif(OnboardingStatus == 'Onboarded')", ct);
            var total = Int(onb, "Total"); var onboarded = Int(onb, "Onboarded");
            coverageGap = total - onboarded;
            _m["mdeSeen"] = total; _m["mdeOnboarded"] = onboarded;

            var byStatus = new Dictionary<string, int>(); var byOs = new Dictionary<string, int>(); var matrix = new List<IReadOnlyList<string>>();
            try
            {
                foreach (var r in await HuntRows("DeviceInfo | where Timestamp > ago(7d) | summarize arg_max(Timestamp, OnboardingStatus, OSPlatform) by DeviceId | summarize Devices=count() by OnboardingStatus, OSPlatform | order by Devices desc", ct))
                {
                    var s = Str(r, "OnboardingStatus") ?? "Unknown"; var o = Str(r, "OSPlatform") ?? "Unknown"; var n = Int(r, "Devices");
                    byStatus[s] = byStatus.GetValueOrDefault(s) + n; byOs[o] = byOs.GetValueOrDefault(o) + n;
                    if (matrix.Count < 15) matrix.Add([Nice(o), Nice(s), n.ToString("N0")]);
                }
            }
            catch (GraphReadException) { /* breakdown omitted */ }

            f.Add(Fd("defender", 3, total == 0 ? "No Defender for Endpoint devices reported in the last 7 days"
                    : $"{(int)Math.Round(100.0 * onboarded / total)}% endpoint onboarding coverage ({onboarded} of {total} devices seen in 7 days)",
                total == 0 || coverageGap > 0 ? "Attention" : "Healthy", "Graph · security/runHuntingQuery (DeviceInfo)",
                recommended: "Every managed endpoint is onboarded to Defender for Endpoint so incidents, ASR and exposure data are complete.",
                scope: total == 0 ? "No devices reported in the last 7 days." : $"{coverageGap} of {total} devices seen in 7 days are not onboarded.",
                impact: "Devices without the sensor produce no alerts, so attacks on them go unseen.",
                next: "Onboard remaining devices through Intune before enforcing ASR or Endpoint DLP.",
                new FindingDetail(
                    [M("Devices seen (7d)", total.ToString("N0")), M("Onboarded", onboarded.ToString("N0"), "ok"), M("Not onboarded", coverageGap.ToString("N0"), coverageGap > 0 ? "bad" : "ok")],
                    [Bd("Onboarding status", Top(byStatus, 6, k => k == "Onboarded" ? "ok" : "bad", Nice)), Bd("Devices by platform", Top(byOs, 6, null, Nice))],
                    matrix.Count == 0 ? null : (IReadOnlyList<DetailTable>)[new DetailTable("Platform and onboarding status", ["Platform", "Status", "Devices"], matrix)])));

            var asr = await Hunt("DeviceEvents | where Timestamp > ago(7d) and ActionType startswith 'Asr' | summarize Events=count(), Devices=dcount(DeviceId)", ct);
            var asrRows = new List<IReadOnlyList<string>>(); var blocked = 0; var audited = 0;
            try
            {
                foreach (var r in await HuntRows("DeviceEvents | where Timestamp > ago(7d) and ActionType startswith 'Asr' | summarize Events=count(), Devices=dcount(DeviceId) by ActionType | order by Events desc | take 15", ct))
                {
                    var at = Str(r, "ActionType") ?? "Unknown"; var ev = Int(r, "Events");
                    if (at.EndsWith("Blocked", StringComparison.OrdinalIgnoreCase)) blocked += ev; else if (at.EndsWith("Audited", StringComparison.OrdinalIgnoreCase)) audited += ev;
                    asrRows.Add([Nice(at), at.EndsWith("Blocked", StringComparison.OrdinalIgnoreCase) ? "Blocked" : at.EndsWith("Audited", StringComparison.OrdinalIgnoreCase) ? "Audit only" : "Other", ev.ToString("N0"), Int(r, "Devices").ToString("N0")]);
                }
            }
            catch (GraphReadException) { /* table omitted */ }
            f.Add(Fd("defender", 4, $"{Int(asr, "Events")} ASR rule events on {Int(asr, "Devices")} devices in the last 7 days", "Info",
                "Graph · security/runHuntingQuery (DeviceEvents)",
                recommended: "ASR rules move from audit to block once false positives are understood.",
                scope: $"{Int(asr, "Events")} events across {Int(asr, "Devices")} devices.",
                impact: "Audit-only ASR events show what would be blocked; they do not protect yet.",
                next: "Review the noisiest rules, tune exclusions, then move proven rules to block.",
                new FindingDetail(
                    [M("Events (7d)", Int(asr, "Events").ToString("N0")), M("Devices", Int(asr, "Devices").ToString("N0")), M("Blocked", blocked.ToString("N0"), "ok"), M("Audit only", audited.ToString("N0"), audited > 0 ? "warn" : null)],
                    null,
                    asrRows.Count == 0 ? null : (IReadOnlyList<DetailTable>)[new DetailTable("Events by rule", ["Rule event", "Mode", "Events", "Devices"], asrRows)])));
        }
        catch (GraphReadException)
        {
            f.Add(Unavail("defender", 3, "Onboarding and ASR coverage unavailable (needs ThreatHunting.Read.All)", "Graph · security/runHuntingQuery", "ThreatHunting.Read.All"));
        }

        _m["incidents"] = open; _m["highIncidents"] = high;
        var improvements = (open > 0 ? 1 : 0) + (scorePct is < 100 ? 1 : 0) + (coverageGap > 0 ? 1 : 0);
        List<Priority> prio = high > 0
            ? [new Priority("Defender incidents", $"{high} high-severity incidents open", "High")]
            : [];
        return new LiveWorkload("defender", scorePct, improvements, f.Select(x => x.CurrentState).ToList(), prio) { Findings = f };
    }

    // ---- Azure (ARM + Resource Graph, read-only) ----
    private async Task<LiveWorkload> CollectAzure(CancellationToken ct)
    {
        var subs = new List<string>();
        await foreach (var s in arm.PageAsync("/subscriptions?api-version=2022-12-01", ct))
            if (Str(s, "subscriptionId") is { } id && Str(s, "state") == "Enabled") subs.Add(id);
        if (subs.Count == 0)
            throw new GraphReadException("No Azure subscriptions visible: grant the app Reader and Security Reader on a subscription (IAM).");

        var defenderOn = 0;
        foreach (var id in subs)
        {
            try
            {
                await foreach (var p in arm.PageAsync($"/subscriptions/{id}/providers/Microsoft.Security/pricings?api-version=2024-01-01", ct))
                    if (p.TryGetProperty("properties", out var pr) && Str(pr, "pricingTier") == "Standard") { defenderOn++; break; }
            }
            catch (GraphReadException e) when (e.Status == HttpStatusCode.Forbidden) { /* Security Reader missing: counts as not enabled */ }
        }

        var assess = await Arg(subs, "securityresources | where type == 'microsoft.security/assessments' | summarize Healthy=countif(properties.status.code=='Healthy'), Unhealthy=countif(properties.status.code=='Unhealthy')", ct);
        var healthy = Int(assess, "Healthy"); var unhealthy = Int(assess, "Unhealthy");
        var pips = Int(await Arg(subs, "resources | where type =~ 'microsoft.network/publicipaddresses' | summarize Count=count()", ct), "Count");
        var resources = Int(await Arg(subs, "resources | summarize Count=count()", ct), "Count");

        var worst = new List<IReadOnlyList<string>>(); var bySeverity = new Dictionary<string, int>();
        try
        {
            foreach (var r in await ArgRows(subs, "securityresources | where type == 'microsoft.security/assessments' and properties.status.code == 'Unhealthy' | summarize Resources=count() by Name=tostring(properties.displayName), Severity=tostring(properties.metadata.severity) | order by Resources desc | take 15", ct))
            {
                var sv = Str(r, "Severity") ?? "Unknown";
                bySeverity[sv] = bySeverity.GetValueOrDefault(sv) + Int(r, "Resources");
                worst.Add([Str(r, "Name") ?? "Unnamed assessment", sv, Int(r, "Resources").ToString("N0")]);
            }
        }
        catch (GraphReadException) { /* table omitted */ }

        var types = new Dictionary<string, int>();
        try
        {
            foreach (var r in await ArgRows(subs, "resources | summarize Count=count() by Type=tolower(type) | order by Count desc | take 10", ct))
                types[Str(r, "Type") ?? "unknown"] = Int(r, "Count");
        }
        catch (GraphReadException) { /* breakdown omitted */ }

        int? score = healthy + unhealthy == 0 ? null : (int)Math.Round(100.0 * healthy / (healthy + unhealthy));
        var improvements = (defenderOn < subs.Count ? 1 : 0) + (unhealthy > 0 ? 1 : 0) + (pips > 0 ? 1 : 0);
        List<Priority> prio = unhealthy > 0
            ? [new Priority("Azure security recommendations", $"{unhealthy} unhealthy Defender for Cloud assessments", "High")]
            : [];

        var f = new List<Finding>
        {
            Fd("azure", 1, $"Defender for Cloud paid plans on {defenderOn} of {subs.Count} subscriptions; {resources:N0} resources",
                defenderOn < subs.Count ? "Attention" : "Healthy", "ARM · Microsoft.Security/pricings and Resource Graph",
                recommended: "Defender for Cloud paid plans enabled on every production subscription.",
                scope: $"{subs.Count - defenderOn} of {subs.Count} subscriptions without a paid plan; {resources:N0} resources in scope.",
                impact: "Subscriptions without paid plans lack threat detection and advanced recommendations.",
                next: "Enable the relevant Defender for Cloud plans, starting with servers, storage and Key Vault.",
                new FindingDetail([M("Subscriptions", subs.Count.ToString()), M("With paid plan", defenderOn.ToString(), defenderOn == subs.Count ? "ok" : "warn"), M("Resources", resources.ToString("N0"))],
                    [Bd("Subscriptions", [("Paid plan enabled", defenderOn, "ok"), ("Free tier only", subs.Count - defenderOn, "bad")]), Bd("Top resource types", Top(types, 8, null))], null)),
            Fd("azure", 2, healthy + unhealthy == 0 ? "No Defender for Cloud assessments found" : $"{unhealthy} unhealthy of {healthy + unhealthy} security assessments",
                healthy + unhealthy == 0 ? "Info" : unhealthy > 0 ? "Attention" : "Healthy", "Resource Graph · securityresources (assessments)",
                recommended: "All security assessments healthy, or have an accepted exemption.",
                scope: healthy + unhealthy == 0 ? "No assessments returned." : $"{unhealthy} of {healthy + unhealthy} assessments unhealthy.",
                impact: "Each unhealthy assessment is a known misconfiguration on at least one resource.",
                next: "Fix the assessments affecting the most resources first.",
                new FindingDetail([M("Healthy", healthy.ToString("N0"), "ok"), M("Unhealthy", unhealthy.ToString("N0"), unhealthy > 0 ? "bad" : "ok")],
                    [Bd("Unhealthy by severity", Top(bySeverity, 4, k => k.Equals("High", StringComparison.OrdinalIgnoreCase) ? "bad" : "warn"))],
                    worst.Count == 0 ? null : (IReadOnlyList<DetailTable>)[new DetailTable("Most common unhealthy assessments", ["Assessment", "Severity", "Resources"], worst)])),
            Fd("azure", 3, $"{pips} public IP addresses to validate for owner and exposure", pips > 0 ? "Attention" : "Healthy", "Resource Graph · resources (publicipaddresses)",
                recommended: "Every public IP has a named owner and a documented reason to be internet-facing.",
                scope: $"{pips} public IP addresses across {subs.Count} subscriptions.",
                impact: "Unowned public endpoints are a common entry point.",
                next: "Confirm owner and exposure for each public IP; remove the ones nobody needs.",
                new FindingDetail([M("Public IPs", pips.ToString("N0"), pips > 0 ? "warn" : "ok")], null, null)),
            Fd("azure", 4, "Backup baseline and Key Vault secret expiry are not collected yet", "Info", "Not collected in this build",
                recommended: "Backup coverage and secret expiry tracked for production workloads.",
                scope: "Not yet collected.", impact: "Gaps here are invisible in this view until the connector is extended.",
                next: "Product Owner to confirm whether these checks belong in the next phase.", null),
        };
        return new LiveWorkload("azure", score, improvements, f.Select(x => x.CurrentState).ToList(), prio) { Findings = f };
    }

    // ---- helpers ----
    private static Finding Fd(string workload, int n, string state, string status, string source, string recommended, string scope, string impact, string next, FindingDetail? detail) =>
        new($"{workload}-{n}", $"{workload.ToUpperInvariant()}-LIVE-{n}", state, recommended, scope, impact, next, status, source, detail);

    private static Finding Unavail(string workload, int n, string state, string source, string permission) =>
        new($"{workload}-{n}", $"{workload.ToUpperInvariant()}-LIVE-{n}", state, NextAction: $"{PermissionsHint} Needs {permission}.",
            Status: "Unavailable", Source: source);

    private static DetailMetric M(string label, string value, string? tone = null) => new(label, value, tone);

    private static DetailBreakdown Bd(string title, IEnumerable<(string Label, int Count, string? Tone)> items, string? note = null) =>
        new(title, items.Where(i => i.Count > 0).Select(i => new BreakdownItem(i.Label, i.Count, i.Tone)).ToList(), note);

    private static IEnumerable<(string, int, string?)> Top(Dictionary<string, int> d, int n, Func<string, string?>? tone, Func<string, string>? label = null) =>
        d.OrderByDescending(x => x.Value).ThenBy(x => x.Key).Take(n).Select(x => (label?.Invoke(x.Key) ?? x.Key, x.Value, tone?.Invoke(x.Key)));


    private static string StateLabel(string? s) => s switch
    {
        "enabled" => "Enabled", "disabled" => "Disabled", "enabledForReportingButNotEnforced" => "Report-only", _ => "Unknown",
    };

    /// <summary>camelCase or snake_case identifier to words ("microsoftAuthenticatorPush" becomes "Microsoft Authenticator Push").</summary>
    private static string Nice(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return s;
        var words = Regex.Replace(s.Replace('_', ' '), "(?<=[a-z0-9])(?=[A-Z])", " ");
        return char.ToUpperInvariant(words[0]) + words[1..];
    }


    private async Task<IReadOnlyList<JsonElement>> HuntRows(string kql, CancellationToken ct)
    {
        var res = await graph.QueryAsync("/v1.0/security/runHuntingQuery", JsonSerializer.Serialize(new { Query = kql }), ct);
        return res.TryGetProperty("results", out var rows) && rows.ValueKind == JsonValueKind.Array ? rows.EnumerateArray().ToList() : [];
    }

    private async Task<IReadOnlyList<JsonElement>> ArgRows(List<string> subs, string kql, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { subscriptions = subs, query = kql, options = new { resultFormat = "objectArray" } });
        var res = await arm.QueryAsync("/providers/Microsoft.ResourceGraph/resources?api-version=2022-10-01", body, ct);
        return res.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array ? data.EnumerateArray().ToList() : [];
    }
}

internal static class FluentExtensions
{
    public static TOut Pipe<TIn, TOut>(this TIn value, Func<TIn, TOut> f) => f(value);
}
