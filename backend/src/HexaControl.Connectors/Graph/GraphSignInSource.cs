using System.Globalization;
using System.Net;
using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Connectors.Graph;

/// <summary>
/// One shared limiter for the sign-in reporting API (about 5 requests per 10 seconds per app per tenant, spec section 5).
/// It waits for a free slot for a short time, then gives up so the caller can return a partial result with a reason.
/// </summary>
public sealed class ReportingLimiter(int permits = 5, TimeSpan? window = null)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromSeconds(10);
    private readonly Queue<DateTime> _stamps = new();
    private readonly Lock _gate = new();

    public async Task<bool> TryAcquireAsync(TimeSpan maxWait, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        while (true)
        {
            TimeSpan wait;
            lock (_gate)
            {
                var now = DateTime.UtcNow;
                while (_stamps.Count > 0 && now - _stamps.Peek() >= _window) _stamps.Dequeue();
                if (_stamps.Count < permits) { _stamps.Enqueue(now); return true; }
                wait = _stamps.Peek() + _window - now;
            }
            if (DateTime.UtcNow - started + wait > maxWait) return false;
            await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(5), ct);
        }
    }
}

/// <summary>
/// ENG-002 evidence source on Microsoft Graph v1.0. GET only (ReadOnlyGuardHandler stays unchanged).
/// Identifiers are validated before they are placed in a path or filter, and OData values are escaped.
/// What each failure means is kept apart: no permission, no licence, throttled, connector off and failure are different states.
/// </summary>
public sealed class GraphSignInSource(GraphReader graph, ReportingLimiter limiter) : ISignInEvidenceSource
{
    private const string UserSelect = "id,displayName,userPrincipalName,accountEnabled";
    // Small retry budget on purpose: a throttled read turns into a partial result with a reason, not a long wait.
    private static readonly GraphCallOptions Quick = new(ThrottleRetries: 2, MaxWaitSeconds: 10);
    private static readonly TimeSpan LimiterWait = TimeSpan.FromSeconds(12);

    public async Task<UserSearch> SearchUsersAsync(string query, CancellationToken ct)
    {
        if (!graph.Configured) return new([], SourceState.ConnectorOff, []);
        var q = ODataSafe.Literal(query);
        var path = $"/v1.0/users?$filter={Uri.EscapeDataString($"startswith(userPrincipalName,{q}) or startswith(displayName,{q})")}&$select={UserSelect}&$top=10";
        try
        {
            var root = await graph.GetAsync(path, ct, Quick);
            var users = new List<UserCandidate>();
            if (root.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Array)
                foreach (var e in v.EnumerateArray().Take(10)) if (MapUser(e) is { } u) users.Add(u);
            return new(users, SourceState.Ok, []);
        }
        catch (GraphReadException ex) { return new([], Classify(ex, out var m, "User.Read.All"), m); }
    }

    public async Task<UserFetch> GetUserAsync(string userId, CancellationToken ct)
    {
        if (!Guid.TryParse(userId, out var gid)) throw new ArgumentException("Invalid user id.");
        if (!graph.Configured) return new(null, SourceState.ConnectorOff, []);
        try
        {
            var e = await graph.GetAsync($"/v1.0/users/{gid}?$select={UserSelect}", ct, Quick);
            return new(MapUser(e), SourceState.Ok, []);
        }
        catch (GraphReadException ex) when (ex.Status == HttpStatusCode.NotFound) { return new(null, SourceState.Ok, []); }
        catch (GraphReadException ex) { return new(null, Classify(ex, out var m, "User.Read.All"), m); }
    }

    public async Task<GroupFetch> GroupIdsOfAsync(string userId, CancellationToken ct)
    {
        if (!Guid.TryParse(userId, out var gid)) throw new ArgumentException("Invalid user id.");
        if (!graph.Configured) return new([], SourceState.ConnectorOff, []);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? next = $"/v1.0/users/{gid}/transitiveMemberOf/microsoft.graph.group?$select=id&$top=100";
        try
        {
            for (var page = 0; next is not null && page < 20; page++)
            {
                var root = await graph.GetAsync(next, ct, Quick);
                if (root.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Array)
                    foreach (var g in v.EnumerateArray()) if (Str(g, "id") is { } id) ids.Add(id);
                next = root.TryGetProperty("@odata.nextLink", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            }
            return new(ids, SourceState.Ok, []);
        }
        catch (GraphReadException ex) when (ex.Status == HttpStatusCode.NotFound) { return new([], SourceState.Ok, []); }
        catch (GraphReadException ex) { return new([], Classify(ex, out var m, "GroupMember.Read.All"), m); }
    }

    public async Task<SignInRead> ReadSignInsAsync(string userId, DateTimeOffset from, DateTimeOffset to, int maxEvents, CancellationToken ct)
    {
        if (!Guid.TryParse(userId, out var gid)) throw new ArgumentException("Invalid user id.");
        var limits = new List<string>();
        if (!graph.Configured) return new([], SourceState.ConnectorOff, false, [], limits);

        // The id is a Guid and the dates are DateTimeOffset values formatted here: nothing typed by a person reaches this filter.
        string D(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var filter = $"userId eq {ODataSafe.Literal(gid.ToString())} and createdDateTime ge {D(from)} and createdDateTime le {D(to)}";
        string? next = $"/v1.0/auditLogs/signIns?$filter={Uri.EscapeDataString(filter)}&$top=100";

        var events = new List<SignInCaseEvent>();
        var skipped = 0;
        var truncated = false;
        try
        {
            for (var page = 0; next is not null && page < 20; page++)
            {
                if (!await limiter.TryAcquireAsync(LimiterWait, ct))
                {
                    limits.Add("The shared limit on reading sign-in logs was reached before all pages were read.");
                    return new(events, SourceState.Throttled, truncated, [], limits);
                }
                var root = await graph.GetAsync(next, ct, Quick);
                if (root.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Array)
                    foreach (var e in v.EnumerateArray())
                    {
                        if (events.Count >= maxEvents) { truncated = true; break; }
                        var m = Map(e);
                        if (m is null) skipped++; else events.Add(m);
                    }
                next = !truncated && root.TryGetProperty("@odata.nextLink", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                if (truncated) break;
            }
            if (next is not null && !truncated) truncated = true;      // page budget reached
        }
        catch (GraphReadException ex)
        {
            var state = Classify(ex, out var missing, "AuditLog.Read.All");
            if (state == SourceState.NoLicence) limits.Add("Reading sign-in logs needs Entra ID P1 or P2.");
            if (state == SourceState.Throttled && ex.RetryAfter is { } ra) limits.Add($"Microsoft asked to wait {(int)Math.Ceiling(ra.TotalSeconds)} seconds before reading again.");
            return new(events, state, truncated, missing, limits);
        }
        if (skipped > 0) limits.Add($"{skipped} sign-in record(s) had no id or time and were left out.");
        return new(events, SourceState.Ok, truncated, [], limits);
    }

    /// <summary>
    /// Maps a Graph failure to one state. The licence code is matched on the short error code only; the exact value is to be confirmed in the tenant probe.
    /// </summary>
    private static SourceState Classify(GraphReadException ex, out IReadOnlyList<string> missing, string permission)
    {
        missing = [];
        if (ex.Status == HttpStatusCode.TooManyRequests) return SourceState.Throttled;
        if (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            if (ex.Code is not null && ex.Code.Contains("NonPremium", StringComparison.OrdinalIgnoreCase)) return SourceState.NoLicence;
            missing = [permission];
            return SourceState.NoPermission;
        }
        return SourceState.Failed;
    }

    private static string? Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static UserCandidate? MapUser(JsonElement e)
    {
        var id = Str(e, "id");
        if (id is null || !Guid.TryParse(id, out _)) return null;
        var enabled = !(e.TryGetProperty("accountEnabled", out var ae) && ae.ValueKind == JsonValueKind.False);
        return new UserCandidate(id, Str(e, "displayName") ?? Str(e, "userPrincipalName") ?? id, Str(e, "userPrincipalName") ?? "", enabled);
    }

    /// <summary>Null when the record has no id or time. The request id is the sign-in id (Graph has no separate field; confirm in the probe).</summary>
    private static SignInCaseEvent? Map(JsonElement e)
    {
        var id = Str(e, "id");
        if (id is null || !InvestigationInput.IsEventId(id)) return null;
        if (!DateTimeOffset.TryParse(Str(e, "createdDateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)) return null;

        var status = e.TryGetProperty("status", out var s) ? s : default;
        var code = status.ValueKind == JsonValueKind.Object && status.TryGetProperty("errorCode", out var c) && c.TryGetInt32(out var n) ? n : 0;

        List<CaPolicyResult>? policies = null;                  // null = Microsoft did not return the list
        if (e.TryGetProperty("appliedConditionalAccessPolicies", out var ap) && ap.ValueKind == JsonValueKind.Array)
        {
            policies = [];
            foreach (var p in ap.EnumerateArray())
                policies.Add(new CaPolicyResult(Str(p, "displayName") ?? "Unnamed policy", Str(p, "result") ?? "unknown", Strings(p, "enforcedGrantControls"), Strings(p, "enforcedSessionControls")));
        }

        var dev = e.TryGetProperty("deviceDetail", out var d) ? d : default;
        string? place = null;
        if (e.TryGetProperty("location", out var l) && l.ValueKind == JsonValueKind.Object)
            place = string.Join(", ", new[] { Str(l, "city"), Str(l, "state"), Str(l, "countryOrRegion") }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } j ? j : null;

        return new SignInCaseEvent(id, at, Str(e, "appDisplayName") ?? "", Str(e, "clientAppUsed"), Str(e, "correlationId"), id,
            SignInOutcome.For(code), code, Str(status, "failureReason"), Str(status, "additionalDetails"),
            Str(e, "conditionalAccessStatus"), policies, Str(e, "ipAddress"), place, Str(dev, "deviceId"), Str(dev, "displayName"), Str(e, "authenticationRequirement"));
    }

    private static List<string> Strings(JsonElement el, string name) =>
        el.TryGetProperty(name, out var g) && g.ValueKind == JsonValueKind.Array ? g.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
}
