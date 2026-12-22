using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HexaControl.Core;

// ---- Ports. Implemented in Connectors (Microsoft Graph, read-only) and Infrastructure (invented data for demo and tests). ----

/// <summary>An entity the engineer picked with @ in the composer. The label is replaced by a placeholder before anything goes to the AI.</summary>
public sealed record PickedEntity(string Type, string Id, string Label);

public sealed record DirectoryEntity(string Type, string Id, string Label, string? Detail);
public sealed record LookupResult(IReadOnlyList<DirectoryEntity> Items, IReadOnlyList<string> MissingPermissions);

public interface IDirectoryLookup
{
    /// <summary>Type is user, group or device. The query has been validated by <see cref="LookupQuery"/> before this is called.</summary>
    Task<LookupResult> SearchAsync(string type, string query, CancellationToken ct);
}

public sealed record AppliedPolicy(string Name, string Result, IReadOnlyList<string> GrantControls);

/// <summary>One sign-in attempt. Deliberately has no IP address, location or UPN: the investigation does not need them.</summary>
public sealed record SignInEvent(
    DateTimeOffset At, string App, bool Succeeded, int ErrorCode, string? Reason, string ConditionalAccess,
    IReadOnlyList<AppliedPolicy>? Policies, bool? DeviceCompliant, bool? DeviceManaged, string? ClientApp);

public sealed record SignInResult(
    IReadOnlyList<SignInEvent> Events, IReadOnlyList<string> MissingPermissions, IReadOnlyList<string> Limits, bool Truncated, bool Failed);

public interface ISignInReader
{
    Task<SignInResult> ReadAsync(string userId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

// ---- Input safety (spec 5.7) ----

public static class LookupQuery
{
    public static readonly string[] Types = ["user", "group", "device"];
    private static readonly Regex Allowed = new(@"^[\p{L}\p{N} .'@_-]{2,64}$", RegexOptions.Compiled);

    public static bool TryValidate(string? type, string? query, out string clean, out string error)
    {
        clean = ""; error = "";
        if (type is null || !Types.Contains(type)) { error = "Type must be user, group or device."; return false; }
        var q = (query ?? "").Trim();
        if (!Allowed.IsMatch(q)) { error = "Type 2 to 64 letters, numbers, spaces or . ' @ _ -"; return false; }
        clean = q;
        return true;
    }
}

public static class ODataSafe
{
    /// <summary>A string literal for $filter: single quotes doubled. Callers still validate the value first; this is the second layer.</summary>
    public static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
}

// ---- Time range ("yesterday" uses the browser's time zone; the exact range and zone are always shown) ----

public sealed record TimeRange(DateTimeOffset From, DateTimeOffset To, string Label, string Zone, bool ZoneFellBack)
{
    public string Describe()
    {
        var tz = TimeZoneFor(Zone);
        string F(DateTimeOffset d) => TimeZoneInfo.ConvertTime(d, tz).ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture);
        var off = tz.GetUtcOffset(From);
        var sign = off < TimeSpan.Zero ? "-" : "+";
        return $"{F(From)} to {F(To)} ({Zone}, UTC{sign}{off.Duration():hh\\:mm})";
    }

    internal static TimeZoneInfo TimeZoneFor(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { return TimeZoneInfo.Utc; }
    }
}

public static class TimeRangeParser
{
    public const int MaxDays = 30;
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex LastN = new(@"\b(?:last|past)\s+(\d{1,3})\s+(day|days|hour|hours)\b", O);
    private static readonly Regex Yesterday = new(@"\byesterday\b", O);
    private static readonly Regex Today = new(@"\btoday\b", O);
    private static readonly Regex LastWeek = new(@"\b(last|past)\s+week\b", O);
    private static readonly Regex ThisWeek = new(@"\bthis\s+week\b", O);
    private static readonly Regex Last24 = new(@"\b(last|past)\s+24\s*h(ours?)?\b", O);

    /// <summary>A message that is only a time phrase, such as "and last week?". Used for follow-ups.</summary>
    public static readonly Regex TimeOnly = new(
        @"^\s*(and|what about|how about|try)?\s*(the\s+)?(today|yesterday|this week|(last|past)\s+(week|24\s*h(ours?)?|\d{1,3}\s+(days?|hours?)))\s*\??\s*$", O);

    /// <summary>Null when the message names no time range. Error when it names one that is not allowed.</summary>
    public static TimeRange? Parse(string message, string? timeZone, DateTimeOffset nowUtc, out string? error)
    {
        error = null;
        var fell = false;
        var zoneId = string.IsNullOrWhiteSpace(timeZone) ? "UTC" : timeZone!.Trim();
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
        catch { tz = TimeZoneInfo.Utc; zoneId = "UTC"; fell = !string.IsNullOrWhiteSpace(timeZone); }

        var local = TimeZoneInfo.ConvertTime(nowUtc, tz);
        DateTimeOffset Midnight(DateTime d) => new(d.Date, tz.GetUtcOffset(d.Date));
        var startToday = Midnight(local.DateTime);

        if (Yesterday.IsMatch(message)) return new TimeRange(Midnight(local.DateTime.AddDays(-1)), startToday, "yesterday", zoneId, fell);
        if (Today.IsMatch(message)) return new TimeRange(startToday, nowUtc, "today so far", zoneId, fell);
        if (Last24.IsMatch(message)) return new TimeRange(nowUtc.AddHours(-24), nowUtc, "the last 24 hours", zoneId, fell);
        if (LastWeek.IsMatch(message)) return new TimeRange(nowUtc.AddDays(-7), nowUtc, "the last 7 days", zoneId, fell);
        if (ThisWeek.IsMatch(message))
        {
            var back = ((int)local.DayOfWeek + 6) % 7;                       // Monday start
            return new TimeRange(Midnight(local.DateTime.AddDays(-back)), nowUtc, "this week so far", zoneId, fell);
        }
        var m = LastN.Match(message);
        if (m.Success)
        {
            var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var hours = m.Groups[2].Value.StartsWith("hour", StringComparison.OrdinalIgnoreCase);
            if (n < 1 || (hours ? n > MaxDays * 24 : n > MaxDays))
            {
                error = $"Sign-in records are only available for the last {MaxDays} days. Choose a shorter range.";
                return null;
            }
            return new TimeRange(hours ? nowUtc.AddHours(-n) : nowUtc.AddDays(-n), nowUtc, $"the last {n} {(hours ? "hour" : "day")}{(n == 1 ? "" : "s")}", zoneId, fell);
        }
        return null;
    }
}

// ---- Which app ----

public static class AppFilter
{
    // Keys are what a person types; the value is matched inside the app name Microsoft reports, so
    // "Microsoft Teams", "Microsoft Teams Web Client" and similar Teams client names all match "Teams".
    private static readonly (string Key, string Match, string Display)[] Known =
    [
        ("teams", "Teams", "Teams"), ("outlook", "Outlook", "Outlook"), ("sharepoint", "SharePoint", "SharePoint"),
        ("onedrive", "OneDrive", "OneDrive"), ("exchange", "Exchange", "Exchange Online"), ("azure portal", "Azure Portal", "Azure portal"),
    ];

    public static (string Key, string Match, string Display)? Detect(string message) =>
        Known.Cast<(string, string, string)?>().FirstOrDefault(k => message.Contains(k!.Value.Item1, StringComparison.OrdinalIgnoreCase));

    public static (string Key, string Match, string Display)? ByKey(string? key) =>
        key is null ? null : Known.Cast<(string, string, string)?>().FirstOrDefault(k => k!.Value.Item1 == key);
}

// ---- Plain-language explanation of Microsoft sign-in error codes. Fixed text: the AI never writes a cause. ----

public sealed record ErrorExplanation(string Title, string Meaning, string NextCheck);

public static class SignInErrors
{
    private static readonly Dictionary<int, ErrorExplanation> Codes = new()
    {
        [50053] = new("The account is locked", "Microsoft locked the account after too many failed sign-in attempts.", "Check in Entra whether the account is locked and wait for the lockout to end, or ask the user to reset the password."),
        [50057] = new("The account is disabled", "The user account is turned off.", "Check whether the account is enabled in Entra, and why it was disabled."),
        [50055] = new("The password has expired", "The user must set a new password.", "Ask the user to reset the password."),
        [50126] = new("Wrong username or password", "The user typed a username or password that Microsoft did not accept.", "Ask the user to retry or reset the password. Several in a row can lock the account."),
        [50034] = new("The account was not found", "No account matches the name that was typed.", "Check the sign-in name the user typed and which directory it belongs to."),
        [50074] = new("A second step (MFA) is required", "The sign-in needs multi-factor authentication and it was not completed.", "Check that the user can reach their authenticator method and has registered one."),
        [50076] = new("A second step (MFA) is required by policy", "A policy requires multi-factor authentication for this sign-in.", "Check that the user has registered an MFA method and can use it from this place."),
        [50079] = new("The user must register for MFA", "The user has no second sign-in method registered yet.", "Ask the user to register an MFA method, or check the registration campaign."),
        [50097] = new("The device must be identified", "The sign-in needs a known device and the device did not identify itself.", "Check that the device is registered or joined to Entra."),
        [50158] = new("An extra security check was not passed", "An external security check required by a policy was not completed.", "Check which policy asks for the extra check."),
        [53000] = new("The device does not meet the required state", "A Conditional Access policy needs a compliant device and this device is not compliant.", "Check whether the device is marked compliant in Intune, and which compliance rule it fails."),
        [53001] = new("The device is not joined to the domain", "A Conditional Access policy needs a domain-joined or hybrid-joined device.", "Check how the device is joined in Entra."),
        [53003] = new("Blocked by a Conditional Access policy", "A Conditional Access policy blocked this sign-in.", "Open the policy named in this record and check its conditions and exclusions."),
        [65001] = new("The app needs consent", "The user or an administrator has not yet agreed to what this app may access.", "Check the app's permission consent in Entra."),
    };

    public static ErrorExplanation Explain(int code) =>
        Codes.TryGetValue(code, out var e) ? e
        : new($"Sign-in error {code}", "Microsoft returned a code this tool does not explain yet. The reason Microsoft gave is shown with the attempt.",
              $"Look up error code {code} in Microsoft's sign-in error reference.");
}

// ---- Analyser: turns records into the answer. Deterministic templates, no AI. ----

public static class SignInAnalyser
{
    private const int TimelineMax = 20;

    public static (string Headline, string Confidence, AnswerBlock Timeline, AnswerBlock Metrics, AnswerBlock Checks, List<string> Unknowns)
        Analyse(IReadOnlyList<SignInEvent> events, string subject, string? appDisplay, TimeRange range, SignInResult read)
    {
        var ordered = events.OrderBy(e => e.At).ToList();
        var failed = ordered.Where(e => !e.Succeeded).ToList();
        var unknowns = new List<string>();
        string headline, confidence;

        if (ordered.Count == 0)
        {
            headline = $"No sign-in attempts were found{(appDisplay is null ? "" : $" for {appDisplay}")} for {subject} between {range.Describe()}.";
            confidence = Confidence.Unknown;
            unknowns.Add("Nothing here shows why the person could not sign in. The records may be outside what Microsoft keeps (usually 30 days with Entra ID P1 or P2, 7 days otherwise).");
            unknowns.Add("Only interactive sign-ins are read. A sign-in from another app, or one that never reached Microsoft, would not appear.");
        }
        else if (failed.Count == 0)
        {
            headline = $"{subject} signed in successfully {ordered.Count} time{(ordered.Count == 1 ? "" : "s")}{(appDisplay is null ? "" : $" to {appDisplay}")} in this period. No failure was recorded.";
            confidence = Confidence.Confirmed;
            unknowns.Add("A problem the user saw may have happened outside this period or in a different app.");
        }
        else
        {
            var last = ordered[^1];
            var worst = failed[^1];
            var why = SignInErrors.Explain(worst.ErrorCode);
            var blockedBy = worst.Policies?.FirstOrDefault(p => p.Result.Equals("failure", StringComparison.OrdinalIgnoreCase));
            var cause = why.Title;
            if (worst.ErrorCode == 53000 || (blockedBy?.GrantControls.Any(g => g.Contains("compliantDevice", StringComparison.OrdinalIgnoreCase)) ?? false))
                cause = "a compliant device is required";
            headline = last.Succeeded
                ? $"The latest attempt at {TimeZoneInfo.ConvertTime(last.At, TimeRange.TimeZoneFor(range.Zone)):HH:mm} ({range.Zone}) succeeded. {failed.Count} earlier attempt{(failed.Count == 1 ? "" : "s")} failed: {cause}."
                : $"Blocked: {char.ToLowerInvariant(cause[0])}{cause[1..]}. {failed.Count} of {ordered.Count} attempt{(ordered.Count == 1 ? "" : "s")} failed{(appDisplay is null ? "" : $" for {appDisplay}")}.";
            confidence = Confidence.Confirmed;   // a direct record with an error code backs this
            if (worst.Policies is null)
                unknowns.Add("Which Conditional Access policy applied was not returned. Reading policy results usually needs the Policy.Read.All permission.");
            if (worst.DeviceCompliant is null && worst.ErrorCode == 53000)
                unknowns.Add("Whether the device is compliant right now was not checked. This answer only reports what the sign-in record says.");
        }

        var timeline = new AnswerBlock("Timeline", "Sign-in attempts",
            Timeline: ordered.TakeLast(TimelineMax).Select(Describe).ToList());
        var metrics = new AnswerBlock("Metrics", "Attempts", Metrics:
        [
            new MetricItem("Attempts", ordered.Count.ToString(CultureInfo.InvariantCulture)),
            new MetricItem("Failed", failed.Count.ToString(CultureInfo.InvariantCulture)),
            new MetricItem("Succeeded", (ordered.Count - failed.Count).ToString(CultureInfo.InvariantCulture)),
        ]);

        var checks = new List<string>();
        foreach (var code in failed.Select(f => f.ErrorCode).Distinct().Take(3)) checks.Add(SignInErrors.Explain(code).NextCheck);
        if (checks.Count == 0) checks.Add("If the problem continues, widen the time range or tell me which app the person was using.");
        var checkBlock = new AnswerBlock("Steps", "Next safe checks (read-only)", checks);

        if (read.Truncated) unknowns.Add($"Only the most recent {ordered.Count} records were read. Older attempts in this range are not shown.");
        if (ordered.Count > TimelineMax) unknowns.Add($"The timeline shows the latest {TimelineMax} of {ordered.Count} attempts.");
        return (headline, confidence, timeline, metrics, checkBlock, unknowns);
    }

    private static TimelineItem Describe(SignInEvent e)
    {
        var app = string.IsNullOrWhiteSpace(e.App) ? "Unknown app" : e.App;
        if (e.Succeeded) return new TimelineItem(e.At, $"Signed in to {app}", e.ClientApp is { Length: > 0 } ? $"Using {e.ClientApp}" : null, "ok");
        var why = SignInErrors.Explain(e.ErrorCode);
        var parts = new List<string> { $"Error code {e.ErrorCode}.", why.Meaning };
        if (!string.IsNullOrWhiteSpace(e.Reason)) parts.Add($"Microsoft's reason: {e.Reason}");
        foreach (var p in e.Policies?.Where(p => p.Result.Equals("failure", StringComparison.OrdinalIgnoreCase)) ?? [])
            parts.Add($"Policy that blocked it: {p.Name}{(p.GrantControls.Count > 0 ? $" (needs: {string.Join(", ", p.GrantControls)})" : "")}");
        return new TimelineItem(e.At, $"Failed to sign in to {app}: {why.Title}", string.Join(" ", parts), "bad");
    }
}

// ---- Orchestrator ----

public sealed class InvestigationService(ISignInReader reader, IAuditStore audit, TimeProvider clock)
{
    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..8];

    private static AdvisorAnswer Ask(string headline, string why, AnswerContext ctx, IEnumerable<NextAction>? choices = null) =>
        new(RequestTypes.Investigation, AnswerStatus.NeedsClarification, headline, Confidence.Unknown, [], [], [why], (choices ?? []).ToList(), ctx);

    public async Task<AdvisorAnswer> RunAsync(ChatRequest req, string message, string callerOid, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var ctx = req.Context ?? new AnswerContext();
        var user = (req.Picked ?? []).FirstOrDefault(p => p.Type == "user");

        // The app: from this message, else carried over from the previous answer so "and last week?" keeps the app.
        var app = AppFilter.Detect(message) ?? AppFilter.ByKey(ctx.App);
        var carry = new AnswerContext(ctx.UserToken, ctx.GroupToken, ctx.From, ctx.To, null, app?.Key);

        if (user is null)
            return Ask("Which person is this about? Type @ and choose them from the list.",
                "Names typed as plain text are not used, because they cannot be matched to the right account or kept out of the AI service reliably.", carry);
        if (!Guid.TryParse(user.Id, out var userGuid))
            throw new ArgumentException("The picked user is not valid.");

        TimeRange? range = TimeRangeParser.Parse(message, req.TimeZone, now, out var rangeError);
        if (rangeError is not null) throw new ArgumentException(rangeError);
        if (range is null && ctx.From is not null && ctx.To is not null
            && DateTimeOffset.TryParse(ctx.From, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var f0)
            && DateTimeOffset.TryParse(ctx.To, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t0)
            && (t0 - f0).TotalDays <= TimeRangeParser.MaxDays + 1)
            range = new TimeRange(f0, t0, "the same period as before", string.IsNullOrWhiteSpace(req.TimeZone) ? "UTC" : req.TimeZone!, false);
        if (range is null)
            return Ask("Which time period should I look at?", "I need a time range so I look at the right sign-in records.", carry,
                [new NextAction("Today", "ask", "today"), new NextAction("Yesterday", "ask", "yesterday"), new NextAction("Last 7 days", "ask", "last 7 days")]);

        var subject = "the user";
        var result = await reader.ReadAsync(userGuid.ToString(), range.From, range.To, ct);
        var matched = app is null ? result.Events : result.Events.Where(e => e.App.Contains(app.Value.Match, StringComparison.OrdinalIgnoreCase)).ToList();
        var outcome = SignInAnalyser.Analyse(matched, subject, app?.Display, range, result);

        var unknowns = new List<string>(outcome.Unknowns);
        var limits = new List<string>(result.Limits) { $"Time zone: {range.Zone}. Range: {range.Describe()}." };
        if (range.ZoneFellBack) limits.Add("Your browser's time zone was not recognised, so UTC was used.");
        if (app is not null) limits.Add($"Showing attempts to {app.Value.Display} only (app names containing \"{app.Value.Match}\").");

        string status, headline = outcome.Headline, confidence = outcome.Confidence;
        var blocks = new List<AnswerBlock>();
        if (result.MissingPermissions.Count > 0)
        {
            status = AnswerStatus.Partial;
            headline = $"I could not read the sign-in records. Microsoft refused access: the permission {string.Join(" and ", result.MissingPermissions)} is missing or not approved.";
            confidence = Confidence.Unknown;
            unknowns.Insert(0, "This is not the same as \"no sign-in attempts\": nothing could be read. An administrator needs to grant the permission and approve it.");
        }
        else if (result.Failed)
        {
            status = AnswerStatus.Error;
            headline = "I could not read the sign-in records right now. Please try again.";
            confidence = Confidence.Unknown;
        }
        else
        {
            status = AnswerStatus.Answered;
            if (matched.Count > 0) { blocks.Add(outcome.Metrics); blocks.Add(outcome.Timeline); blocks.Add(outcome.Checks); }
        }

        var evidence = new EvidenceItem("Entra", "Microsoft Entra sign-in logs (read-only)", now, $"1 user · {range.Label} · {app?.Display ?? "all apps"}",
            result.MissingPermissions, limits);
        var actions = new List<NextAction>();
        if (status is AnswerStatus.Answered) actions.Add(new NextAction("Look at the last 7 days", "ask", "last 7 days"));

        var answer = new AdvisorAnswer(RequestTypes.Investigation, status, headline, confidence, [evidence], blocks, unknowns, actions,
            new AnswerContext(ctx.UserToken, null, range.From.ToString("o", CultureInfo.InvariantCulture), range.To.ToString("o", CultureInfo.InvariantCulture), null, app?.Key));

        // Audit (spec 5.9): who asked, what kind, a hash of the target, how many rows, when, outcome. No names, prompts or results.
        audit.Append(new AuditEvent(Guid.NewGuid().ToString(), now, callerOid, "", $"investigation:{Hash(userGuid.ToString())}", "investigation",
            $"rows={matched.Count}", status));
        return answer;
    }
}
