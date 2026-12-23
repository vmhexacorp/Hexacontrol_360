using System.Globalization;
using System.Security.Cryptography;

namespace HexaControl.Core;

// ---- Audit (built first, before any lookup can run) ----

/// <summary>
/// Writes ENG-002 audit events to the hash-chained store: caller object id, subject object id, tenant, case id, window, action, result count, time.
/// Never a user principal name, IP address, search text, payload or token.
/// </summary>
public sealed class InvestigationAudit(IAuditStore store, InvestigationOptions opt, TimeProvider clock)
{
    public const string Decision = "signin-investigation";
    public static readonly string[] Actions = ["lookup", "search", "view", "analyze", "export", "denied", "device", "followup", "change-draft"];

    public void Record(string action, string callerOid, string? subjectOid, string? caseId, WindowUtc? window, int? count, string outcome)
    {
        if (!Actions.Contains(action)) throw new ArgumentException("Unknown audit action.");
        store.Append(new AuditEvent(Guid.NewGuid().ToString(), clock.GetUtcNow(), callerOid, "", caseId ?? "", Decision, "", outcome,
            SubjectObjectId: subjectOid, TenantId: opt.TenantId, CaseId: caseId,
            Window: window is null ? null : $"{window.From.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}/{window.To.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}",
            Action: action, ResultCount: count));
    }
}

// ---- Access control ----

public enum AccessDecision { Allowed, NotEnabled, RoleDenied, TenantDenied }

public sealed class InvestigationAccess(InvestigationOptions opt, InvestigationAudit audit)
{
    /// <summary>The feature flag, then the role, then the tenant. A refusal on role or tenant is audited as "denied" (no detail about what was asked).</summary>
    public AccessDecision Check(Caller c)
    {
        if (!opt.Enabled) return AccessDecision.NotEnabled;
        if (!c.MayInvestigate) { audit.Record("denied", c.Oid, null, null, null, null, "role"); return AccessDecision.RoleDenied; }
        if (!TenantOk(c)) { audit.Record("denied", c.Oid, null, null, null, null, "tenant"); return AccessDecision.TenantDenied; }
        return AccessDecision.Allowed;
    }

    private bool TenantOk(Caller c)
    {
        if (string.IsNullOrWhiteSpace(c.TenantId)) return !opt.RequireTenantClaim;
        return !string.IsNullOrWhiteSpace(opt.TenantId) && string.Equals(c.TenantId, opt.TenantId, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record ScopeResult(bool Allowed, UserCandidate? User, SourceState State, IReadOnlyList<string> MissingPermissions);

/// <summary>R4: who may be searched. Empty AllowedGroupIds means nobody, unless AllUsers is true. Unknown and out-of-scope look the same.</summary>
public sealed class SubjectScope(ISignInEvidenceSource src, InvestigationOptions opt)
{
    public async Task<ScopeResult> CheckAsync(string userId, CancellationToken ct)
    {
        var fetched = await src.GetUserAsync(userId, ct);
        if (fetched.State != SourceState.Ok) return new(false, null, fetched.State, fetched.MissingPermissions);
        if (fetched.User is null) return new(false, null, SourceState.Ok, []);          // unknown subject: same outcome as out of scope
        var member = await InScopeAsync(userId, ct);
        return new(member.Allowed, member.Allowed ? fetched.User : null, member.State, member.MissingPermissions);
    }

    public async Task<(bool Allowed, SourceState State, IReadOnlyList<string> MissingPermissions)> InScopeAsync(string userId, CancellationToken ct)
    {
        if (opt.AllUsers) return (true, SourceState.Ok, []);
        var allowed = opt.AllowedGroupIds.Where(g => Guid.TryParse(g, out _)).Select(g => Guid.Parse(g).ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (allowed.Count == 0) return (false, SourceState.Ok, []);
        var groups = await src.GroupIdsOfAsync(userId, ct);
        if (groups.State != SourceState.Ok) return (false, groups.State, groups.MissingPermissions);    // fail closed
        return (groups.GroupIds.Any(allowed.Contains), SourceState.Ok, []);
    }

    /// <summary>Keeps only people the caller may investigate. People who are not in scope are dropped without a trace in the response.</summary>
    public async Task<(IReadOnlyList<UserCandidate> Users, SourceState State, IReadOnlyList<string> MissingPermissions)> FilterAsync(IReadOnlyList<UserCandidate> users, CancellationToken ct)
    {
        var kept = new List<UserCandidate>();
        foreach (var u in users.Take(10))
        {
            var r = await InScopeAsync(u.Id, ct);
            if (r.State != SourceState.Ok) return ([], r.State, r.MissingPermissions);
            if (r.Allowed) kept.Add(u);
        }
        return (kept, SourceState.Ok, []);
    }
}

// ---- Cases: server memory only, owner-bound, 60 minutes ----

public sealed class CaseStore(InvestigationOptions opt, TimeProvider clock)
{
    private readonly Lock _gate = new();
    private readonly List<(string Owner, SignInCase Case, DateTimeOffset Expires)> _items = [];

    public void Add(string owner, SignInCase c)
    {
        lock (_gate)
        {
            Purge();
            while (_items.Count(i => i.Owner == owner) >= opt.MaxCasesPerUser) _items.RemoveAt(_items.FindIndex(i => i.Owner == owner));
            _items.Add((owner, c, clock.GetUtcNow().AddMinutes(opt.CaseMinutes)));
        }
    }

    /// <summary>Null when the case does not exist, has expired or belongs to someone else: all three look the same to the caller.</summary>
    public SignInCase? Get(string owner, string caseId)
    {
        lock (_gate)
        {
            Purge();
            return _items.FirstOrDefault(i => i.Owner == owner && i.Case.CaseId == caseId).Case;
        }
    }

    /// <summary>Replaces a case the owner already holds (the diagnosis is stored on it). The expiry is not extended.</summary>
    public void Replace(string owner, SignInCase c)
    {
        lock (_gate)
        {
            Purge();
            var i = _items.FindIndex(x => x.Owner == owner && x.Case.CaseId == c.CaseId);
            if (i >= 0) _items[i] = (owner, c, _items[i].Expires);
        }
    }

    public void Reset() { lock (_gate) _items.Clear(); }
    private void Purge() { var now = clock.GetUtcNow(); _items.RemoveAll(i => i.Expires <= now); }
}

// ---- Time window (R7) ----

public sealed record SearchWindow(WindowUtc Utc, string Zone, bool ZoneFellBack, TimeZoneInfo Tz);

public static class SignInWindow
{
    public static SearchWindow Compute(SignInSearchRequest r, InvestigationOptions o)
    {
        var zoneId = string.IsNullOrWhiteSpace(r.TimeZone) ? "UTC" : r.TimeZone.Trim();
        var fell = false;
        TimeZoneInfo tz;
        try { if (zoneId.Length > 64) throw new ArgumentException(); tz = TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
        catch { tz = TimeZoneInfo.Utc; zoneId = "UTC"; fell = !string.IsNullOrWhiteSpace(r.TimeZone); }

        if (!DateOnly.TryParseExact(r.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new ArgumentException("Choose a date.");
        var end = date;
        if (!string.IsNullOrWhiteSpace(r.EndDate) && !DateOnly.TryParseExact(r.EndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out end))
            throw new ArgumentException("The end date is not valid.");
        if (end < date) throw new ArgumentException("The end date is before the start date.");

        DateTimeOffset ToUtc(DateTime local)
        {
            if (tz.IsInvalidTime(local)) throw new ArgumentException("That local time does not exist (clock change). Choose another time.");
            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), tz), TimeSpan.Zero);
        }

        DateTimeOffset from, to;
        if (!string.IsNullOrWhiteSpace(r.Time))
        {
            if (!TimeOnly.TryParseExact(r.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                throw new ArgumentException("The time must look like 10:30.");
            var half = r.HalfWindowMinutes ?? o.HalfWindowMinutes;
            if (half is < 1 or > 720) throw new ArgumentException("The time range must be between 1 and 720 minutes either side.");
            var centre = ToUtc(date.ToDateTime(t));
            from = centre.AddMinutes(-half); to = centre.AddMinutes(half);
        }
        else
        {
            from = ToUtc(date.ToDateTime(TimeOnly.MinValue));
            to = ToUtc(end.AddDays(1).ToDateTime(TimeOnly.MinValue));
        }
        if ((to - from).TotalDays > o.MaxWindowDays) throw new ArgumentException($"Choose a window of {o.MaxWindowDays} days or less.");
        return new SearchWindow(new WindowUtc(from, to), zoneId, fell, tz);
    }

    /// <summary>The line the person confirms: who, when (local and UTC), which app. Example: "Searching: Alex Example, 21 Dec 10:00-11:00 Asia/Kolkata (04:30-05:30 UTC), app Teams".</summary>
    public static string Describe(string subject, SearchWindow w, string? app)
    {
        static string Span(DateTimeOffset a, DateTimeOffset b, bool dates)
        {
            var c = CultureInfo.InvariantCulture;
            if (a.Date == b.Date) return dates ? $"{a.ToString("d MMM", c)} {a:HH:mm}-{b:HH:mm}" : $"{a:HH:mm}-{b:HH:mm}";
            return $"{a.ToString("d MMM HH:mm", c)} - {b.ToString("d MMM HH:mm", c)}";
        }
        var from = TimeZoneInfo.ConvertTime(w.Utc.From, w.Tz);
        var to = TimeZoneInfo.ConvertTime(w.Utc.To, w.Tz);
        var uf = w.Utc.From.ToUniversalTime();
        var ut = w.Utc.To.ToUniversalTime();
        var utcNeedsDates = uf.Date != ut.Date || uf.Date != from.Date;      // same calendar day as the local start: times alone are clear
        return $"Searching: {subject}, {Span(from, to, true)} {w.Zone} ({Span(uf, ut, utcNeedsDates)} UTC), {(app is null ? "all apps" : "app " + app)}";
    }
}

// ---- The service the endpoints call ----

public sealed class SignInCaseService(ISignInEvidenceSource src, SubjectScope scope, CaseStore cases, InvestigationAudit audit, InvestigationOptions opt, TimeProvider clock, SignInPlaybooks? playbooks = null, IDeviceEvidenceSource? devices = null)
{
    public static string StateName(SourceState s) => s switch
    {
        SourceState.Ok => EvidenceStates.Ok, SourceState.NoPermission => EvidenceStates.NoPermission, SourceState.NoLicence => EvidenceStates.NoLicence,
        SourceState.Throttled => EvidenceStates.Throttled, SourceState.ConnectorOff => EvidenceStates.ConnectorOff, _ => EvidenceStates.Error,
    };

    public async Task<UserLookupResponse> LookupAsync(Caller c, SignInLookupRequest r, CancellationToken ct)
    {
        if (!LookupQuery.TryValidate("user", r.Query, out var q, out var error)) throw new ArgumentException(error);
        var found = await src.SearchUsersAsync(q, ct);
        if (found.State != SourceState.Ok)
        {
            audit.Record("lookup", c.Oid, null, null, null, 0, StateName(found.State));
            return new([], StateName(found.State), found.MissingPermissions, []);
        }
        var kept = await scope.FilterAsync(found.Users, ct);
        audit.Record("lookup", c.Oid, null, null, null, kept.Users.Count, StateName(kept.State));
        var notes = kept.Users.Count == 0 && kept.State == SourceState.Ok
            ? new[] { "No matching person among the people you may investigate. A person who does not exist and one outside your assigned scope look the same here." }
            : [];
        return new(kept.Users, StateName(kept.State), kept.MissingPermissions, notes);
    }

    public async Task<SignInCase> SearchAsync(Caller c, SignInSearchRequest r, CancellationToken ct)
    {
        if (!Guid.TryParse(r.SubjectUserId, out var gid)) throw new ArgumentException("Choose a person first.");
        var subjectId = gid.ToString();
        var window = SignInWindow.Compute(r, opt);
        var (appNames, appDisplay) = ResolveApp(r.App);
        var corr = string.IsNullOrWhiteSpace(r.CorrelationId) ? null : r.CorrelationId.Trim();
        if (corr is not null && !Guid.TryParse(corr, out _)) throw new ArgumentException("The correlation ID must look like a GUID.");

        var now = clock.GetUtcNow();
        var sc = await scope.CheckAsync(subjectId, ct);
        if (sc.State == SourceState.Ok && !sc.Allowed)
        {
            audit.Record("denied", c.Oid, subjectId, null, window.Utc, null, "scope");
            throw new SubjectDeniedException();
        }

        var limits = new List<string>
        {
            "Only interactive sign-ins are included (Microsoft Graph v1.0). Token refreshes and other non-interactive sign-ins are not shown: open the Non-interactive tab of the sign-in logs in the Entra admin center to check them.",
            $"Microsoft keeps sign-in records for about {opt.RetentionDays} days with Entra ID P1 or P2 (confirm for your tenant). Older sign-ins cannot be shown.",
        };
        if (window.ZoneFellBack) limits.Add("Your browser's time zone was not recognised, so UTC was used.");
        if (window.Utc.To > now.AddHours(-1)) limits.Add("This window includes the last hour. Recent sign-ins can take a while to appear, so a very recent attempt may not be listed yet.");
        var missing = new List<string>();
        var subjectName = sc.User?.DisplayName ?? "the person";
        var interpreted = SignInWindow.Describe(subjectName, window, appDisplay);

        string state; string status; var events = new List<SignInCaseEvent>(); var truncated = false;
        if (sc.State != SourceState.Ok)
        {
            state = StateName(sc.State); status = EvidenceStatus.Unavailable; missing.AddRange(sc.MissingPermissions);
            limits.Add("The person could not be checked against your assigned scope, so nothing was read.");
        }
        else if (window.Utc.To < now.AddDays(-opt.RetentionDays))
        {
            state = EvidenceStates.OutsideRetention; status = EvidenceStatus.Unavailable;
            limits.Add("This window is older than the sign-in records Microsoft keeps, so nothing was requested. This is not the same as \"no sign-ins\".");
        }
        else
        {
            if (window.Utc.From < now.AddDays(-opt.RetentionDays)) limits.Add("Part of this window is older than the sign-in records Microsoft keeps, so the earlier part is empty by design.");
            var read = await src.ReadSignInsAsync(subjectId, window.Utc.From, window.Utc.To, opt.MaxEvents, ct);
            limits.AddRange(read.Limits);
            missing.AddRange(read.MissingPermissions);
            truncated = read.Truncated;
            var all = read.Events.Select(Clean).ToList();
            IEnumerable<SignInCaseEvent> kept = all;
            if (appNames is not null) kept = kept.Where(e => appNames.Any(n => e.App.Contains(n, StringComparison.OrdinalIgnoreCase)));
            if (corr is not null) kept = kept.Where(e => string.Equals(e.CorrelationId, corr, StringComparison.OrdinalIgnoreCase));
            events = kept.OrderBy(e => e.TimeUtc).ToList();
            if (appNames is not null || corr is not null) limits.Add($"{events.Count} of {all.Count} sign-ins in this window match the filter.");
            if (truncated) limits.Add($"Only the first {opt.MaxEvents} sign-ins in this window were read, and filters were applied after reading. Narrow the window to see the rest.");

            switch (read.State)
            {
                case SourceState.Ok:
                    state = events.Count == 0 ? EvidenceStates.NoEvents : EvidenceStates.Ok;
                    status = EvidenceStatus.Complete;
                    break;
                case SourceState.Throttled:
                    state = EvidenceStates.Throttled;
                    status = events.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Unavailable;
                    limits.Add("Microsoft limits how fast sign-in logs can be read. What was read before the limit is shown. Try again in a minute.");
                    break;
                case SourceState.NoPermission: state = EvidenceStates.NoPermission; status = EvidenceStatus.Unavailable; break;
                case SourceState.NoLicence: state = EvidenceStates.NoLicence; status = EvidenceStatus.Unavailable; break;
                case SourceState.ConnectorOff: state = EvidenceStates.ConnectorOff; status = EvidenceStatus.Unavailable; break;
                default: state = EvidenceStates.Error; status = EvidenceStatus.Unavailable; break;
            }
            if (state == EvidenceStates.Ok || state == EvidenceStates.NoEvents)
            {
                var noCa = events.Count(e => e.CaPolicies is null);
                if (noCa > 0)
                {
                    status = EvidenceStatus.Partial;
                    limits.Add($"Microsoft did not return which Conditional Access policies applied for {noCa} of {events.Count} sign-ins, so no policy is named for them. Reading this may need the Policy.Read.ConditionalAccess or Policy.Read.All permission (not confirmed).");
                }
                if (truncated) status = EvidenceStatus.Partial;
            }
        }

        var caseId = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        var result = new SignInCase(caseId, opt.TenantId ?? "", subjectId, subjectName, window.Utc, window.Zone, appDisplay, events,
            events.Count == 1 ? [events[0].Id] : [], status, state, [], [], limits, missing.Distinct().ToList(), now, "NOT_DEPLOYED", interpreted, truncated);
        cases.Add(c.Oid, result);
        audit.Record("search", c.Oid, subjectId, caseId, window.Utc, events.Count, state);
        return result;
    }

    public EventView View(Caller c, string caseId, string eventId)
    {
        var cs = InvestigationInput.IsCaseId(caseId) ? cases.Get(c.Oid, caseId) : null;
        var ev = cs is not null && InvestigationInput.IsEventId(eventId) ? cs.Events.FirstOrDefault(e => e.Id == eventId) : null;
        if (cs is null || ev is null) throw new CaseNotFoundException();
        audit.Record("view", c.Oid, cs.SubjectUserId, cs.CaseId, cs.WindowUtc, 1, "ok");
        var notes = new List<string>();
        if (ev.CaPolicies is null) notes.Add("Microsoft did not return which Conditional Access policies applied to this sign-in, so none is named.");
        else notes.Add("These results are what Microsoft recorded at the time of the sign-in. The policies may have been changed since.");
        return new EventView(ev, ev.CaPolicies?.Where(p => !p.IsReportOnly).ToList(), ev.CaPolicies?.Where(p => p.IsReportOnly).ToList(), ev.CaPolicies is not null, notes);
    }

    private SignInPlaybooks Playbooks => playbooks ?? SignInPlaybooks.Empty;

    /// <summary>Diagnoses one or more selected sign-ins of the caller's own case. More than one is marked multi-event. The result is kept on the case for export.</summary>
    public Diagnosis Analyze(Caller c, AnalyzeRequest r)
    {
        var cs = InvestigationInput.IsCaseId(r.CaseId) ? cases.Get(c.Oid, r.CaseId!) : null;
        if (cs is null) throw new CaseNotFoundException();
        var ids = (r.SignInIds ?? []).Distinct().ToList();
        if (ids.Count > 50) throw new ArgumentException("Choose 50 sign-ins or fewer.");
        if (ids.Any(i => !InvestigationInput.IsEventId(i) || cs.Events.All(e => e.Id != i))) throw new CaseNotFoundException();   // an id that is not in this case looks like a missing case
        if (ids.Count == 0 && cs.Events.Count > 0) throw new ArgumentException("Choose at least one sign-in to analyse, or choose all.");

        var d = SignInDiagnosis.Run(cs, ids, Playbooks, opt.RetentionDays);
        cases.Replace(c.Oid, cs with { Findings = d.Findings, RecommendedChecks = d.RecommendedChecks, SelectedSignInIds = d.AnalysedIds });
        audit.Record("analyze", c.Oid, cs.SubjectUserId, cs.CaseId, cs.WindowUtc, ids.Count, d.Certainty.ToLowerInvariant());
        return d;
    }

    /// <summary>JSON, CSV or a print view of the caller's own case. IP address and location are left out unless the caller ticked them. Nothing is stored.</summary>
    public ExportFile Export(Caller c, string name, string caseId, ExportRequest r)
    {
        var cs = InvestigationInput.IsCaseId(caseId) ? cases.Get(c.Oid, caseId) : null;
        if (cs is null) throw new CaseNotFoundException();
        var format = (r.Format ?? "").ToLowerInvariant();
        if (!SignInExport.Formats.Contains(format)) throw new ArgumentException("Format must be json, csv or print.");
        var file = SignInExport.Build(cs, format, r.IncludeLocation, c.Oid, InvestigationInput.Clip(name, 100), clock.GetUtcNow());
        audit.Record("export", c.Oid, cs.SubjectUserId, cs.CaseId, cs.WindowUtc, cs.Events.Count, r.IncludeLocation ? format + "+location" : format);
        return file;
    }

    // ---- Phase 3 ----

    /// <summary>What Intune says about the device used in one sign-in of the caller's own case. Off, unconnected or refused all give an UNKNOWN device and the rest of the case still works.</summary>
    public async Task<DeviceEvidence> DeviceAsync(Caller c, string caseId, string signInId, CancellationToken ct)
    {
        var cs = InvestigationInput.IsCaseId(caseId) ? cases.Get(c.Oid, caseId) : null;
        var ev = cs is null || !InvestigationInput.IsEventId(signInId) ? null : cs.Events.FirstOrDefault(e => e.Id == signInId);
        if (cs is null || ev is null) throw new CaseNotFoundException();

        DeviceEvidence R(string state, string summary, DeviceInfo? d = null, IReadOnlyList<string>? missing = null, params string[] notes) =>
            new(ev.Id, state, state == DeviceStates.Ok && d is not null && IsKnownCompliance(d.Compliance) ? Certainty.Confirmed : Certainty.Unknown, summary, d, missing ?? [], notes);
        DeviceEvidence result;
        if (string.IsNullOrWhiteSpace(ev.DeviceId))
            result = R(DeviceStates.NoDevice, "This sign-in did not report a registered device, so there is nothing to look up in Intune.");
        else if (!opt.DeviceCorrelation || devices is null)
            result = R(EvidenceStates.ConnectorOff, "Device state is unknown: the Intune device lookup is not switched on for this tenant.");
        else
        {
            var f = await devices.FindByEntraDeviceIdAsync(InvestigationInput.Clip(ev.DeviceId, 64), ct);
            result = f.State switch
            {
                SourceState.Ok when f.Ambiguous => R(DeviceStates.Ambiguous, "More than one Intune device matches, so none is shown."),
                SourceState.Ok when f.Device is null => R(DeviceStates.NotFound, "Intune has no device with this id. It may be unmanaged, or removed since."),
                SourceState.Ok => R(DeviceStates.Ok, DeviceSummary(f.Device!, ev), f.Device, null, "Intune shows the state now, which may differ from the state at the time of the sign-in."),
                SourceState.NoPermission => R(EvidenceStates.NoPermission, "Device state is unknown: Intune refused access.", null, f.MissingPermissions),
                SourceState.Throttled => R(EvidenceStates.Throttled, "Device state is unknown: Microsoft slowed the reading. Try again in a minute."),
                SourceState.ConnectorOff => R(EvidenceStates.ConnectorOff, "Device state is unknown: Intune is not connected."),
                _ => R(EvidenceStates.Error, "Device state is unknown: Intune could not be read."),
            };
        }
        audit.Record("device", c.Oid, cs.SubjectUserId, cs.CaseId, cs.WindowUtc, result.Device is null ? 0 : 1, result.State);
        return result;
    }

    private static bool IsKnownCompliance(string s) => s is "compliant" or "noncompliant";

    private static string DeviceSummary(DeviceInfo d, SignInCaseEvent ev)
    {
        var text = d.Compliance switch
        {
            "compliant" => "Intune reports this device as compliant now.",
            "noncompliant" => "Intune reports this device as not compliant now.",
            var other => $"Intune reports the compliance state \"{other}\". This tool does not interpret it.",
        };
        if (ev.ErrorCode == 53000 && d.Compliance == "compliant")
            text += " The sign-in record says a compliant device was needed and not met at that time, so compliance may have changed since.";
        return text;
    }

    /// <summary>A fixed question about a case already loaded. No free text, no new tenant read, no AI.</summary>
    public FollowUpAnswer FollowUp(Caller c, string caseId, FollowUpRequest r)
    {
        var cs = InvestigationInput.IsCaseId(caseId) ? cases.Get(c.Oid, caseId) : null;
        if (cs is null) throw new CaseNotFoundException();
        var key = (r.Key ?? "").Trim().ToLowerInvariant();
        if (SignInFollowUps.Keys.All(k => k.Key != key)) throw new ArgumentException("Choose one of the listed questions.");
        SignInCaseEvent? sel = null;
        if (r.SignInId is not null)
        {
            sel = InvestigationInput.IsEventId(r.SignInId) ? cs.Events.FirstOrDefault(e => e.Id == r.SignInId) : null;
            if (sel is null) throw new CaseNotFoundException();
        }
        var a = SignInFollowUps.Answer(cs, key, sel);
        audit.Record("followup", c.Oid, cs.SubjectUserId, cs.CaseId, cs.WindowUtc, a.EvidenceIds.Count, key);
        return a;
    }

    /// <summary>The recommendation an approver would read. Needs a diagnosis first. Names no person.</summary>
    public ChangePackage ChangeDraft(Caller c, string caseId)
    {
        var cs = InvestigationInput.IsCaseId(caseId) ? cases.Get(c.Oid, caseId) : null;
        if (cs is null) throw new CaseNotFoundException();
        var p = SignInChangeDraft.Build(cs, playbooks?.Version ?? "none");
        audit.Record("change-draft", c.Oid, cs.SubjectUserId, cs.CaseId, cs.WindowUtc, cs.Findings.Count, "draft");
        return p;
    }

    public void RecordSubmitted(Caller c, string caseId, string requestId)
    {
        var cs = InvestigationInput.IsCaseId(caseId) ? cases.Get(c.Oid, caseId) : null;
        if (cs is null) throw new CaseNotFoundException();
        audit.Record("change-draft", c.Oid, cs.SubjectUserId, cs.CaseId, cs.WindowUtc, cs.Findings.Count, "submitted " + requestId);
    }

    /// <summary>Reads a typed question into search fields. Nothing is read from the tenant and nothing is stored or audited; the person confirms before any search runs.</summary>
    public SignInQuestionReading Interpret(SignInQuestionRequest r) =>
        SignInQuestion.Parse(r.Question, r.TimeZone, clock.GetUtcNow(), opt.AppAliases.Keys);

    private (string[]? Names, string? Display) ResolveApp(string? app)
    {
        if (string.IsNullOrWhiteSpace(app)) return (null, null);
        var a = app.Trim();
        if (!InvestigationInput.IsAppText(a)) throw new ArgumentException("The app name can use letters, numbers, spaces and . _ - only.");
        if (opt.AppAliases.TryGetValue(a, out var names) && names.Length > 0) return (names, char.ToUpperInvariant(a[0]) + a[1..]);
        return ([a], a);
    }

    /// <summary>Microsoft's text is untrusted: clipped to a sane length. It is only ever shown as text.</summary>
    private static SignInCaseEvent Clean(SignInCaseEvent e) => e with
    {
        App = InvestigationInput.Clip(e.App, 200), Client = e.Client is null ? null : InvestigationInput.Clip(e.Client, 200),
        FailureReason = e.FailureReason is null ? null : InvestigationInput.Clip(e.FailureReason, 500),
        AdditionalDetails = e.AdditionalDetails is null ? null : InvestigationInput.Clip(e.AdditionalDetails, 500),
        DeviceName = e.DeviceName is null ? null : InvestigationInput.Clip(e.DeviceName, 200),
        Location = e.Location is null ? null : InvestigationInput.Clip(e.Location, 200),
        CaPolicies = e.CaPolicies?.Take(50).Select(p => p with { Name = InvestigationInput.Clip(p.Name, 200) }).ToList(),
    };
}
