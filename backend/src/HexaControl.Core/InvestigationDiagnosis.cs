using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HexaControl.Core;

// ENG-002 Phase 2. Deterministic: no AI is used to read a question, diagnose a sign-in or write an answer.

// ---- Playbooks (data/seed/signin-playbooks.json). Every entry is draft-pending-SME. ----

public sealed record PlaybookEntry(int? Code, string Category, string Meaning, string FirstCheck, string Status, bool SmeToConfirm = false);
public sealed record PlaybookCategory(string PortalPath, string PortalUrl, string Prerequisite, string UserImpact, string Validate);

public sealed class SignInPlaybooks(IReadOnlyList<PlaybookEntry> entries, IReadOnlyDictionary<string, PlaybookCategory> categories, PlaybookEntry fallback, string version)
{
    public static readonly SignInPlaybooks Empty = new([], new Dictionary<string, PlaybookCategory>(),
        new(null, "Unknown", "Microsoft returned a code this tool does not explain. The code and Microsoft's reason are shown as written.", "Look up the code", "draft-pending-SME"), "none");

    public string Version => version;
    public IReadOnlyList<PlaybookEntry> Entries => entries;
    public PlaybookEntry Fallback => fallback;
    public PlaybookEntry? For(int code) => entries.FirstOrDefault(e => e.Code == code);
    public PlaybookCategory? Category(string name) => categories.TryGetValue(name, out var c) ? c : null;

    /// <summary>Only static https links on microsoft.com or a subdomain are ever shown or exported. Nothing from a tenant becomes a link.</summary>
    public static bool IsSafeUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        return u.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(u.UserInfo)
            && (u.Host.Equals("microsoft.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase));
    }
}

public static class Certainty { public const string Confirmed = "CONFIRMED", Likely = "LIKELY", Unknown = "UNKNOWN"; }

public sealed record Diagnosis(
    string CaseId, bool MultiEvent, string Certainty, string Headline, IReadOnlyList<CaseFinding> Findings,
    IReadOnlyList<RecommendedCheck> RecommendedChecks, IReadOnlyList<string> Limitations, string PlaybookStatus, IReadOnlyList<string> AnalysedIds);

public sealed record AnalyzeRequest(string? CaseId, IReadOnlyList<string>? SignInIds);

/// <summary>
/// The rules of spec section 6. CONFIRMED needs the event to state it. LIKELY needs two or more listed pieces of evidence.
/// UNKNOWN says what is missing. A Conditional Access policy is named only from an applied entry with result "failure".
/// Report-only results never explain a block. A prompt for more proof is never read as a failed MFA.
/// </summary>
public static class SignInDiagnosis
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static Diagnosis Run(SignInCase c, IReadOnlyList<string> ids, SignInPlaybooks pb, int retentionDays = 30)
    {
        var selected = c.Events.Where(e => ids.Contains(e.Id)).OrderBy(e => e.TimeUtc).ToList();
        if (c.State != EvidenceStates.Ok || selected.Count == 0) return NoEvidence(c, pb, retentionDays);

        var tz = TimeRange.TimeZoneFor(c.TimeZone);
        string T(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, tz).ToString("HH:mm", Inv) + " " + c.TimeZone;

        var findings = new List<(CaseFinding F, SignInCaseEvent E, int Severity)>();
        var checks = new List<RecommendedCheck>();
        var extra = new List<CaseFinding>();

        foreach (var e in selected)
        {
            var known = pb.For(e.ErrorCode);
            var meaningKnown = known is not null && !known.SmeToConfirm;
            var entry = meaningKnown ? known! : pb.Fallback;
            var failing = e.CaPolicies?.Where(p => string.Equals(p.Result, "failure", StringComparison.OrdinalIgnoreCase)).ToList();
            var caCode = e.ErrorCode.ToString(Inv).StartsWith("53", StringComparison.Ordinal);

            var parts = new List<string>();
            if (e.ErrorCode == 0) parts.Add($"Signed in to {Show(e.App)} at {T(e.TimeUtc)}.");
            else
            {
                parts.Add($"{T(e.TimeUtc)} · {Show(e.App)}: " + (meaningKnown ? $"{entry.Meaning}." : $"Microsoft error code {e.ErrorCode}. This tool has no explanation for this code yet{(known?.SmeToConfirm == true ? " (its meaning is not confirmed by a specialist)" : "")}."));
                parts.Add($"Error code {e.ErrorCode}.");
                if (!string.IsNullOrWhiteSpace(e.FailureReason)) parts.Add($"Microsoft's reason: \"{e.FailureReason}\".");
                if (e.Outcome == "interrupted") parts.Add("This is a prompt for more proof, not a failed sign-in. It does not show that the person failed MFA.");
            }
            if (caCode)
            {
                if (e.CaPolicies is null) parts.Add("Conditional Access details are unavailable, so no policy is named.");
                else if (failing!.Count == 0) parts.Add("Microsoft's record lists no failing policy, so none is named.");
                else foreach (var p in failing) parts.Add($"The policy that failed: \"{p.Name}\"{(p.GrantControls.Count > 0 ? $" (needed: {string.Join(", ", p.GrantControls)})" : "")}.");
            }

            // Certainty (spec section 6).
            string certainty; var pieces = new List<string>();
            if (e.ErrorCode == 0) certainty = Certainty.Confirmed;
            else if (meaningKnown && !string.IsNullOrWhiteSpace(e.FailureReason)) certainty = Certainty.Confirmed;
            else if (meaningKnown)
            {
                pieces.Add($"error code {e.ErrorCode}");
                if (caCode && string.Equals(e.CaStatus, "failure", StringComparison.OrdinalIgnoreCase)) pieces.Add("Conditional Access status is failure");
                if (failing is { Count: > 0 }) pieces.Add("an applied policy failed");
                certainty = pieces.Count >= 2 ? Certainty.Likely : Certainty.Unknown;
                parts.Add(certainty == Certainty.Likely
                    ? $"Likely, from: {string.Join("; ", pieces)}. Microsoft gave no reason text."
                    : "Microsoft gave no reason text, so the cause cannot be confirmed.");
            }
            else
            {
                certainty = Certainty.Unknown;
                parts.Add("The exact cause is not known from this record alone.");
            }

            var severity = e.Outcome == "failure" ? 0 : e.Outcome == "interrupted" ? 1 : 2;
            findings.Add((new CaseFinding(entry.Category, certainty, 0, [e.Id], string.Join(" ", parts)), e, severity));

            if (e.ErrorCode != 0)
            {
                var cat = pb.Category(entry.Category);
                var check = meaningKnown ? entry.FirstCheck : pb.Fallback.FirstCheck;
                if (!string.Equals(check, "None", StringComparison.OrdinalIgnoreCase))
                    AddCheck(checks, new RecommendedCheck(check, SafeUrl(cat?.PortalUrl), cat?.Validate ?? "Search again and compare."));
                if (caCode && e.CaPolicies is null)
                {
                    var logs = pb.Category("Interrupted");
                    AddCheck(checks, new RecommendedCheck("Open this sign-in in the sign-in logs and read its Conditional Access tab", SafeUrl(logs?.PortalUrl), "The tab lists each policy and its result."));
                }
            }

            // Report-only results are shown apart and never given as the cause.
            var ro = e.CaPolicies?.Where(p => p.IsReportOnly).ToList();
            if (ro is { Count: > 0 })
                extra.Add(new CaseFinding("report-only", Certainty.Confirmed, 0, [e.Id],
                    $"Report-only policies ({string.Join(", ", ro.Select(p => $"\"{p.Name}\": {p.Result}"))}) did not affect this sign-in, so they do not explain it."));
        }

        // A failure followed by a success is stated (within the case's events, same app).
        string? laterSentence = null;
        foreach (var f in findings.Where(x => x.Severity < 2).OrderBy(x => x.E.TimeUtc))
        {
            var later = c.Events.Where(x => x.Outcome == "success" && x.TimeUtc > f.E.TimeUtc && string.Equals(x.App, f.E.App, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.TimeUtc).FirstOrDefault();
            if (later is null) continue;
            var s = $"A later sign-in to {Show(f.E.App)} at {T(later.TimeUtc)} succeeded.";
            extra.Add(new CaseFinding("later-success", Certainty.Confirmed, 0, [f.E.Id, later.Id], s));
            laterSentence ??= s;
        }

        var ordered = findings.OrderBy(x => x.Severity).ThenByDescending(x => x.E.TimeUtc).ToList();
        var primary = ordered[0];
        var all = ordered.Select(x => x.F).Concat(extra).Select((f, i) => f with { Rank = i + 1 }).ToList();

        var who = c.SubjectDisplayName;
        string headline;
        var pe = primary.E;
        var pEntry = pb.For(pe.ErrorCode);
        var pKnown = pEntry is not null && !pEntry.SmeToConfirm;
        if (primary.Severity == 2) headline = $"{who} signed in to {Show(pe.App)} at {T(pe.TimeUtc)} successfully. No failure was recorded for the sign-ins you chose.";
        else if (primary.Severity == 1) headline = $"{who}'s sign-in to {Show(pe.App)} at {T(pe.TimeUtc)} was interrupted: {(pKnown ? pEntry!.Meaning : $"Microsoft code {pe.ErrorCode}")}. That is a prompt for more proof, not a failed sign-in.";
        else if (pKnown) headline = $"{who}'s sign-in to {Show(pe.App)} at {T(pe.TimeUtc)} failed: {pEntry!.Meaning}.";
        else headline = $"{who}'s sign-in to {Show(pe.App)} at {T(pe.TimeUtc)} failed with Microsoft error code {pe.ErrorCode}{(string.IsNullOrWhiteSpace(pe.FailureReason) ? "" : $" (\"{pe.FailureReason}\")")}. This tool has no confirmed explanation for that code.";
        if (primary.Severity < 2 && pe.ErrorCode.ToString(Inv).StartsWith("53", StringComparison.Ordinal) && pe.CaPolicies?.FirstOrDefault(p => string.Equals(p.Result, "failure", StringComparison.OrdinalIgnoreCase)) is { } named)
            headline += $" The policy that failed: \"{named.Name}\".";
        if (laterSentence is not null && primary.Severity < 2) headline += " " + laterSentence;
        var multi = selected.Count > 1;
        if (multi) headline = $"{selected.Count} sign-ins were analysed together (multi-event). Most important: " + headline;

        return new Diagnosis(c.CaseId, multi, primary.F.Certainty, headline, all, checks.Take(3).ToList(), c.Limitations, pb.Version + " (draft-pending-SME)", selected.Select(e => e.Id).ToList());
    }

    private static Diagnosis NoEvidence(SignInCase c, SignInPlaybooks pb, int retentionDays)
    {
        var scope = c.InterpretedScope.StartsWith("Searching: ", StringComparison.Ordinal) ? c.InterpretedScope["Searching: ".Length..] : c.InterpretedScope;
        var logs = pb.Category("Interrupted");
        var url = SafeUrl(logs?.PortalUrl);
        var checks = new List<RecommendedCheck>();
        string summary;
        switch (c.State)
        {
            case EvidenceStates.NoPermission:
                summary = $"Microsoft refused access to the sign-in records{(c.MissingPermissions.Count > 0 ? $" (permission: {string.Join(", ", c.MissingPermissions)})" : "")}, so nothing can be said about the cause.";
                checks.Add(new("Ask an administrator to grant the missing permission", null, "Search again: the state is no longer no-permission."));
                break;
            case EvidenceStates.NoLicence:
                summary = "Reading sign-in logs needs Microsoft Entra ID P1 or P2, so nothing can be said about the cause.";
                checks.Add(new("Confirm the tenant has Entra ID P1 or P2", url, "Search again: the state is no longer no-licence."));
                break;
            case EvidenceStates.OutsideRetention:
                summary = $"That time is older than the sign-in records Microsoft keeps (about {retentionDays} days), so nothing can be said about the cause.";
                checks.Add(new($"Choose a time within the last {retentionDays} days", null, "Search again with the new time."));
                break;
            case EvidenceStates.Throttled:
                summary = "Microsoft slowed the reading before any sign-in was read, so nothing can be said about the cause yet.";
                checks.Add(new("Wait a minute, then refresh the evidence", null, "Search again: the state is no longer throttled."));
                break;
            case EvidenceStates.ConnectorOff:
                summary = "The connection to Microsoft is not set up, so nothing can be said about the cause.";
                checks.Add(new("Ask an administrator to connect the tenant", null, "Search again: the state is no longer connector-off."));
                break;
            case EvidenceStates.Error:
                summary = "The sign-in records could not be read, so nothing can be said about the cause.";
                checks.Add(new("Try again in a moment", null, "Search again."));
                break;
            default:
                summary = $"No sign-in matched ({scope}). This does not show that the person had no problem. Not visible to this search: non-interactive sign-ins, records older than about {retentionDays} days, and anything the permissions could not read.";
                checks.Add(new("Widen the time window or remove the app filter", url, "Search again and compare the results."));
                checks.Add(new("Open the Non-interactive tab of the sign-in logs for the same person and time", url, "Any non-interactive sign-in for that time is listed there."));
                break;
        }
        var f = new CaseFinding(c.State == EvidenceStates.NoEvents || c.State == EvidenceStates.Ok ? "no-events" : "no-evidence", Certainty.Unknown, 1, [], summary);
        return new Diagnosis(c.CaseId, false, Certainty.Unknown, summary, [f], checks, c.Limitations, pb.Version + " (draft-pending-SME)", []);
    }

    private static void AddCheck(List<RecommendedCheck> list, RecommendedCheck c) { if (!list.Any(x => x.Text == c.Text)) list.Add(c); }
    private static string? SafeUrl(string? url) => SignInPlaybooks.IsSafeUrl(url) ? url : null;
    private static string Show(string app) => string.IsNullOrWhiteSpace(app) ? "an unknown app" : app;
}

// ---- Reading a question (chat entry). Rules only: no AI. ----

public sealed record SignInQuestionRequest(string? Question, string? TimeZone);
public sealed record SignInQuestionReading(string? Person, string? Date, string? Time, string? App, string TimeZone, IReadOnlyList<string> Missing, string Understood);

public static class SignInQuestion
{
    public const int MaxLength = 300;
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Email = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", O);
    private const string Name = @"[\p{L}][\p{L}.'-]*(?:\s+[\p{L}][\p{L}.'-]*){0,2}?";
    private static readonly Regex Why = new($@"\bwhy\s+(?:was|is|did|could|can|can't|couldn't|cannot)\s+(?<p>{Name})\s+(?:blocked|unable|not\s+able|able|sign|log|get|access|fail|locked|denied|kept|prompted|asked)", O);
    private static readonly Regex For = new($@"\b(?:for|of|about)\s+(?<p>{Name})(?=\s+(?:yesterday|today|on|at|around|in|using|from|when)\b|\s*[?.!]|\s*$)", O);
    private static readonly Regex Iso = new(@"\b(\d{4})-(\d{2})-(\d{2})\b", O);
    private static readonly Regex DayMonth = new(@"\b(\d{1,2})(?:st|nd|rd|th)?\s+(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\b", O);
    private static readonly Regex MonthDay = new(@"\b(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\s+(\d{1,2})(?:st|nd|rd|th)?\b", O);
    private static readonly Regex Clock = new(@"\b(\d{1,2})[:.](\d{2})\s*(am|pm)?\b", O);
    private static readonly Regex Hour = new(@"\b(\d{1,2})\s*(am|pm)\b", O);
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
    private static readonly string[] NotNames = ["i", "me", "my", "he", "she", "they", "someone", "somebody", "the user", "user", "a user", "anyone", "it", "this", "that"];

    public static SignInQuestionReading Parse(string? question, string? timeZone, DateTimeOffset nowUtc, IEnumerable<string> appKeys)
    {
        var q = (question ?? "").Trim();
        if (q.Length > MaxLength) throw new ArgumentException($"Keep the question under {MaxLength} characters.");
        var zoneId = string.IsNullOrWhiteSpace(timeZone) ? "UTC" : timeZone.Trim();
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(zoneId); } catch { tz = TimeZoneInfo.Utc; zoneId = "UTC"; }
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, tz).DateTime);

        // Person: an email first, then "why was X ...", then "for X ...".
        string? person = Email.Match(q) is { Success: true } em ? em.Value : null;
        if (person is null && Why.Match(q) is { Success: true } w) person = w.Groups["p"].Value.Trim();
        if (person is null && For.Match(q) is { Success: true } f) person = f.Groups["p"].Value.Trim();
        if (person is not null && (NotNames.Contains(person.ToLowerInvariant()) || !LookupQuery.TryValidate("user", person, out person, out _))) person = null;

        // Date.
        string? date = null;
        if (Regex.IsMatch(q, @"\byesterday\b", O)) date = today.AddDays(-1).ToString("yyyy-MM-dd", Inv);
        else if (Regex.IsMatch(q, @"\btoday\b", O)) date = today.ToString("yyyy-MM-dd", Inv);
        else if (Iso.Match(q) is { Success: true } iso && DateOnly.TryParseExact(iso.Value, "yyyy-MM-dd", Inv, DateTimeStyles.None, out var d1)) date = d1.ToString("yyyy-MM-dd", Inv);
        else if (DayMonth.Match(q) is { Success: true } dm) date = Recent(today, Array.IndexOf(Months, dm.Groups[2].Value.ToLowerInvariant()[..3]) + 1, int.Parse(dm.Groups[1].Value, Inv));
        else if (MonthDay.Match(q) is { Success: true } md) date = Recent(today, Array.IndexOf(Months, md.Groups[1].Value.ToLowerInvariant()[..3]) + 1, int.Parse(md.Groups[2].Value, Inv));

        // Time.
        string? time = null;
        if (Clock.Match(q) is { Success: true } c && int.TryParse(c.Groups[1].Value, out var h) && int.TryParse(c.Groups[2].Value, out var m))
            time = Hm(h, m, c.Groups[3].Value);
        else if (Hour.Match(q) is { Success: true } hr && int.TryParse(hr.Groups[1].Value, out var h2))
            time = Hm(h2, 0, hr.Groups[2].Value);

        var app = appKeys.FirstOrDefault(k => Regex.IsMatch(q, $@"\b{Regex.Escape(k)}\b", O));

        var missing = new List<string>();
        if (person is null) missing.Add("person");
        if (date is null) missing.Add("date");
        var bits = new List<string>();
        if (person is not null) bits.Add($"person \"{person}\"");
        if (date is not null) bits.Add(date);
        if (time is not null) bits.Add($"around {time}");
        if (app is not null) bits.Add($"app {app}");
        var understood = bits.Count == 0 ? "I could not find a person, a date or an app in that question." : "I read this as: " + string.Join(", ", bits) + ".";
        understood += missing.Count == 0 ? " Check it, then press Search." : $" I still need: {string.Join(" and ", missing)}.";
        return new SignInQuestionReading(person, date, time, app, zoneId, missing, understood);
    }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The most recent past occurrence of a day and month (this year, or last year if that day is still ahead).</summary>
    private static string? Recent(DateOnly today, int month, int day)
    {
        try
        {
            var d = new DateOnly(today.Year, month, day);
            if (d > today) d = d.AddYears(-1);
            return d.ToString("yyyy-MM-dd", Inv);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static string? Hm(int h, int m, string ampm)
    {
        if (ampm.Length > 0) { if (h is < 1 or > 12) return null; h = h % 12 + (ampm.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0); }
        return h is >= 0 and <= 23 && m is >= 0 and <= 59 ? $"{h:00}:{m:00}" : null;
    }
}

// ---- Export: JSON, CSV or a print view. Built on demand, never stored. ----

public sealed record ExportRequest(string? Format, bool IncludeLocation = false);
public sealed record ExportFile(byte[] Content, string ContentType, string FileName);

public static class SignInExport
{
    public static readonly string[] Formats = ["json", "csv", "print"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static ExportFile Build(SignInCase c, string format, bool includeLocation, string investigatorOid, string investigatorName, DateTimeOffset now)
    {
        var redactions = new List<string> { "User principal name is not included." };
        if (!includeLocation) redactions.Add("IP address and location are removed (not selected for this export).");
        var stamp = $"signin-case-{c.CaseId[..8]}-{now:yyyyMMdd}";
        var noDiagnosis = c.Findings.Count == 0 ? "No diagnosis was run for this case before it was exported." : null;
        var limits = noDiagnosis is null ? c.Limitations : c.Limitations.Append(noDiagnosis).ToList();

        switch (format)
        {
            case "json":
            {
                var doc = new
                {
                    exportedUtc = now, tenantId = c.TenantId,
                    investigator = new { objectId = investigatorOid, name = investigatorName },
                    subject = new { objectId = c.SubjectUserId, displayName = c.SubjectDisplayName },
                    caseId = c.CaseId, window = new { from = c.WindowUtc.From, to = c.WindowUtc.To, timeZone = c.TimeZone }, appFilter = c.AppFilter,
                    evidenceStatus = c.EvidenceStatus, state = c.State, collectedAt = c.CollectedAt,
                    events = c.Events.Select(e => Project(e, includeLocation)).ToList(),
                    c.Findings, c.RecommendedChecks, limitations = limits, c.MissingPermissions, redactionsApplied = redactions, changeStatus = c.ChangeStatus,
                };
                return new(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(doc, Json)), "application/json", stamp + ".json");
            }
            case "csv":
            {
                var cols = new List<string> { "Event ID", "Time (UTC)", "App", "Result", "Error code", "Microsoft's reason", "More detail", "Conditional Access status", "Policies", "Correlation ID", "Device" };
                if (includeLocation) { cols.Add("IP address"); cols.Add("Location"); }
                var rows = c.Events.Select(e =>
                {
                    var r = new List<string>
                    {
                        e.Id, e.TimeUtc.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), e.App, e.Outcome, e.ErrorCode.ToString(CultureInfo.InvariantCulture),
                        e.FailureReason ?? "", e.AdditionalDetails ?? "", e.CaStatus ?? "",
                        e.CaPolicies is null ? "unavailable" : string.Join("; ", e.CaPolicies.Select(p => $"{p.Name}: {p.Result}")), e.CorrelationId ?? "", e.DeviceName ?? "",
                    };
                    if (includeLocation) { r.Add(e.Ip ?? ""); r.Add(e.Location ?? ""); }
                    return (IReadOnlyList<string>)r;
                });
                var body = CsvSafe.Document(cols, rows) + "\r\n" + CsvSafe.Cell("Redactions applied: " + string.Join(" ", redactions)) + "\r\n";
                return new(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(body)).ToArray(), "text/csv; charset=utf-8", stamp + ".csv");
            }
            case "print":
                return new(Encoding.UTF8.GetBytes(Html(c, includeLocation, investigatorName, now, redactions, limits)), "text/html; charset=utf-8", stamp + ".html");
            default:
                throw new ArgumentException("Format must be json, csv or print.");
        }
    }

    private static object Project(SignInCaseEvent e, bool includeLocation) => new
    {
        e.Id, e.TimeUtc, e.App, e.Client, e.CorrelationId, e.RequestId, e.Outcome, e.ErrorCode, e.FailureReason, e.AdditionalDetails, e.CaStatus,
        caPolicies = e.CaPolicies?.Select(p => new { p.Name, p.Result, p.GrantControls, p.SessionControls }),
        e.DeviceId, e.DeviceName, e.Requirement,
        ip = includeLocation ? e.Ip : null, location = includeLocation ? e.Location : null,
    };

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static string Html(SignInCase c, bool includeLocation, string investigator, DateTimeOffset now, List<string> redactions, IReadOnlyList<string> limits)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Sign-in investigation case</title>")
          .Append("<style>body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#10243a}table{border-collapse:collapse;width:100%;font-size:13px}th,td{border:1px solid #cbd6e1;padding:5px 7px;text-align:left;vertical-align:top;overflow-wrap:anywhere}h1{font-size:22px}h2{font-size:16px;margin-top:20px}.m{color:#5f7187}@media print{a{color:inherit}}</style></head><body>");
        sb.Append("<h1>Sign-in investigation case</h1>");
        sb.Append($"<p class=\"m\">Exported {H(now.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))} UTC by {H(investigator)} · Tenant {H(c.TenantId)} · Case {H(c.CaseId)}</p>");
        sb.Append($"<p><b>{H(c.InterpretedScope)}</b></p><p>Evidence: {H(c.EvidenceStatus)} · State: {H(c.State)} · Collected {H(c.CollectedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))} UTC · Nothing was changed in the tenant.</p>");
        sb.Append("<h2>Findings</h2>");
        if (c.Findings.Count == 0) sb.Append("<p>No diagnosis was run for this case before it was exported.</p>");
        else { sb.Append("<ol>"); foreach (var f in c.Findings) sb.Append($"<li><b>{H(f.Certainty)}</b> · {H(f.Type)}: {H(f.Summary)}</li>"); sb.Append("</ol>"); }
        sb.Append("<h2>Next checks</h2>");
        if (c.RecommendedChecks.Count == 0) sb.Append("<p>None.</p>");
        else
        {
            sb.Append("<ol>");
            foreach (var k in c.RecommendedChecks)
                sb.Append($"<li>{H(k.Text)}{(SignInPlaybooks.IsSafeUrl(k.PortalUrl) ? $" (<a href=\"{H(k.PortalUrl)}\" rel=\"noopener noreferrer\">portal</a>)" : "")}<br><span class=\"m\">How to validate: {H(k.Validate)}</span></li>");
            sb.Append("</ol>");
        }
        sb.Append("<h2>Sign-ins</h2><table><thead><tr><th>Time (UTC)</th><th>App</th><th>Result</th><th>Error</th><th>Microsoft's reason</th><th>Conditional Access</th><th>Event ID</th>")
          .Append(includeLocation ? "<th>IP / location</th>" : "").Append("</tr></thead><tbody>");
        foreach (var e in c.Events)
        {
            sb.Append($"<tr><td>{H(e.TimeUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))}</td><td>{H(e.App)}</td><td>{H(e.Outcome)}</td><td>{e.ErrorCode}</td><td>{H(e.FailureReason)}</td>")
              .Append($"<td>{(e.CaPolicies is null ? "unavailable" : H(string.Join("; ", e.CaPolicies.Select(p => $"{p.Name}: {p.Result}"))))}</td><td>{H(e.Id)}</td>");
            if (includeLocation) sb.Append($"<td>{H(e.Ip)} {H(e.Location)}</td>");
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table><h2>Limits</h2><ul>");
        foreach (var l in limits) sb.Append($"<li>{H(l)}</li>");
        sb.Append("</ul><h2>Redactions applied</h2><ul>");
        foreach (var r in redactions) sb.Append($"<li>{H(r)}</li>");
        sb.Append("</ul></body></html>");
        return sb.ToString();
    }
}
