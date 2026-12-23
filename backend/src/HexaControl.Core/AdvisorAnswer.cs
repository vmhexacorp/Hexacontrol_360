using System.Text.RegularExpressions;

namespace HexaControl.Core;

// ---- Answer contract (spec section 6). One shape for every advisor answer so the UI has one card layout. ----

public static class RequestTypes
{
    public const string General = "GENERAL_KNOWLEDGE";
    public const string TenantQuery = "TENANT_QUERY";
    public const string Investigation = "INVESTIGATION";
    public const string Report = "REPORT";
    public const string ChangeDraft = "CHANGE_DRAFT";

    /// <summary>Types that need user-level tenant evidence (names, sign-ins, devices). Consultant and ProductAdmin only.</summary>
    public static bool NeedsUserLevel(string t) => t is TenantQuery or Investigation or Report;
}

public static class AnswerStatus
{
    public const string Answered = "answered";
    public const string NeedsClarification = "needs_clarification";
    public const string Partial = "partial";
    public const string Unsupported = "unsupported";
    public const string Error = "error";
}

public static class Confidence
{
    /// <summary>A direct record backs the answer.</summary>
    public const string Confirmed = "confirmed";
    /// <summary>A hypothesis or a validated draft that has not been checked against the tenant yet.</summary>
    public const string Likely = "likely";
    public const string Unknown = "unknown";
}

/// <summary>Where an answer came from. MissingPermissions names the Graph permission that was refused, so an empty result is never confused with "no access".</summary>
public sealed record EvidenceItem(
    string Workload, string Source, DateTimeOffset CollectedAt, string Scope,
    IReadOnlyList<string> MissingPermissions, IReadOnlyList<string> Limits);

public sealed record MetricItem(string Label, string Value);

/// <summary>
/// A display block. Kind is Metrics, Table, Timeline, Steps, PolicyDraft or Links; only the matching fields are filled.
/// Table and Timeline arrive in later phases with the user-level readers.
/// </summary>
public sealed record AnswerBlock(
    string Kind, string? Title = null, IReadOnlyList<string>? Items = null, IReadOnlyList<GuidanceSource>? Links = null,
    AdvisorResult? Policy = null, IReadOnlyList<MetricItem>? Metrics = null, IReadOnlyList<TimelineItem>? Timeline = null, TableData? Table = null);

/// <summary>A table block. Rows holds the first page only (50); Total is the full count. Pageable tables load more rows from the answer's rows endpoint. Cells are plain text.</summary>
public sealed record TableData(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, int Total, bool Pageable = false);

/// <summary>Status is ok, warn or bad. Title and Detail are built from fixed templates; tenant strings in Detail are plain text only.</summary>
public sealed record TimelineItem(DateTimeOffset At, string Title, string? Detail, string Status);

public sealed record NextAction(string Label, string Kind, string Value);

/// <summary>Carries the picked entity and time range so a follow-up ("and last week?") works. Tokens only, never names.</summary>
public sealed record AnswerContext(string? UserToken = null, string? GroupToken = null, string? From = null, string? To = null, string? EventId = null, string? App = null, string? Rule = null, string? Topic = null, string? Filter = null, string? Domain = null, string? Goal = null, string? ScopeId = null, string? ModeId = null, string? Scenario = null);

public sealed record AdvisorAnswer(
    string RequestType, string Status, string Headline, string Confidence,
    IReadOnlyList<EvidenceItem> Evidence, IReadOnlyList<AnswerBlock> Blocks, IReadOnlyList<string> Unknowns,
    IReadOnlyList<NextAction> NextActions, AnswerContext Context, string? Label = null, string? ExportId = null);

public sealed class AdvisorFeatureOptions
{
    /// <summary>D1: may the Advisor show names, UPNs, sign-ins and device names? Off until the Product Owner approves. Never sent to the AI either way.</summary>
    public bool UserLevelEvidence { get; set; }
}

// ---- Request type classifier ----

/// <summary>
/// Deterministic first pass: the question is classified by rules on the server, before any model call, so a tenant
/// question can never be answered from the library and a user-level question never reaches the AI.
/// </summary>
public static class RequestClassifier
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private static readonly Regex Investigation = new(
        @"\b(why\s+(could|can|can't|cannot|couldn't|was|is|did)\b.*\b(sign|log)\s?-?\s?(in|on)|(can't|cannot|couldn't|unable to|failed to|not able to)\s+(sign|log)\s?-?\s?(in|on)|why\s+(was|were|is|did|can't|couldn't)\b.*\b(blocked|denied|locked\s+out)\b|sign[\s-]?in\s+(fail\w*|error\w*|problem\w*|issue\w*|blocked)|who\s+(changed|modified|deleted)|what\s+blocked)\b", O);
    private static readonly Regex Report = new(@"\b(report|export|csv|spreadsheet|excel)\b", O);
    private static readonly Regex Tenant = new(
        @"\b(which|what|how many|list|show|find)\b.*\b(licen[cs]es?|users?|devices?|members?|groups?|sign[\s-]?ins?|laptops?|machines?)\b.*\b(assigned|in|of|for|has|have|are|is|non-?compliant|compliant|stale|inactive)\b|\bassigned\s+licen[cs]es?\b|\bwho\s+(has|have|is|are|in|of|among)\b|\b(who|which|what|how many)\b.*\b(missing|without|lack(ing)?)\b.*\b(licen[cs]es?|E[135]|F[135])\b", O);
    private static readonly Regex Howto = new(@"^\s*(how\s+(do|does|can|to|should|is|are)|what\s+(is|are|does)|explain|where\s+(do|can)|tell me about|difference between)\b", O);

    public static string Classify(string message)
    {
        var m = message ?? "";
        // A "how do I ..." / "what is ..." question is documentation, even when it mentions devices or users.
        var howto = Howto.IsMatch(m);
        if (!howto && Investigation.IsMatch(m)) return RequestTypes.Investigation;
        if (!howto && Report.IsMatch(m)) return RequestTypes.Report;
        if (!howto && Tenant.IsMatch(m)) return RequestTypes.TenantQuery;
        return howto ? RequestTypes.General : RequestTypes.ChangeDraft;
    }
}

// ---- Tokeniser (spec 5.2 to 5.4) ----

/// <summary>
/// Replaces identifiers with placeholders before text goes to the AI: emails and UPNs ({user1}), URLs and domains ({url1}),
/// IP addresses ({ip1}) and GUIDs ({id1}). One instance per request: tokens are numbered by first appearance, so tokenising the
/// history and then the message in the same order gives the same tokens every turn without storing anything on the server.
/// Restore puts the original text back in the answer shown to the user.
/// </summary>
public sealed class Tokeniser
{
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    // Order matters: emails before domains, URLs before domains, GUIDs before anything numeric.
    private static readonly (string Prefix, Regex Pattern)[] Rules =
    [
        ("user", new Regex(@"[A-Za-z0-9._%+'-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+", O)),
        ("url", new Regex(@"\b(?:https?|ftp)://[^\s<>""')\]]+", O)),
        ("id", new Regex(@"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", O)),
        ("ip", new Regex(@"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b", O)),
        ("ip", new Regex(@"(?<![\w:])(?:[0-9a-f]{1,4}:){2,7}[0-9a-f]{1,4}(?![\w:])", O)),
        ("url", new Regex(@"\b(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+(?:com|net|org|io|co|uk|in|edu|gov|info|biz|dev|app|cloud|online|xyz|ru|cn|de|fr)(?:/[^\s<>""')\]]*)?\b", O)),
    ];

    private readonly Dictionary<string, string> _tokenFor = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _original = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _next = new(StringComparer.Ordinal);

    public int Count => _original.Count;

    private readonly List<(string Label, string Token)> _entities = [];

    /// <summary>A picked user, group or device. Its label (a name) is replaced everywhere it appears, longest first, before the identifier rules run.</summary>
    public void RegisterEntity(string type, string label)
    {
        var prefix = type switch { "user" => "user", "group" => "group", "device" => "device", _ => null };
        if (prefix is null || string.IsNullOrWhiteSpace(label) || label.Trim().Length < 2) return;
        var token = TokenFor(prefix, label.Trim());
        if (!_entities.Any(e => e.Token == token)) { _entities.Add((label.Trim(), token)); _entities.Sort((a, b) => b.Label.Length.CompareTo(a.Label.Length)); }
    }

    public string Tokenise(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var s = text;
        foreach (var (label, token) in _entities)
            s = Regex.Replace(s, @"@?" + Regex.Escape(label), token, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (var (prefix, rx) in Rules)
            s = rx.Replace(s, m => TokenFor(prefix, m.Value));
        return s;
    }

    private string TokenFor(string prefix, string value)
    {
        var key = prefix + "|" + value;
        if (_tokenFor.TryGetValue(key, out var t)) return t;
        _next[prefix] = _next.GetValueOrDefault(prefix) + 1;
        t = "{" + prefix + _next[prefix] + "}";
        _tokenFor[key] = t;
        _original[t] = value;
        return t;
    }

    /// <summary>Puts originals back. Unknown tokens (invented by the model) are left as they are.</summary>
    public string Restore(string? text)
    {
        if (string.IsNullOrEmpty(text) || _original.Count == 0) return text ?? "";
        return Placeholder.Replace(text, m => _original.TryGetValue(m.Value, out var o) ? o : m.Value);
    }

    private static readonly Regex Placeholder = new(@"\{(?:user|group|device|url|id|ip)\d+\}", RegexOptions.Compiled);
}

// ---- CSV safety (spec 5.8). Used by the export endpoints in the later phases. ----

public static class CsvSafe
{
    /// <summary>Neutralises spreadsheet formulas: a cell that starts with = + - @ tab or CR gets a leading apostrophe, then is quoted when needed.</summary>
    public static string Document(IReadOnlyList<string> columns, IEnumerable<IReadOnlyList<string>> rows)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(string.Join(',', columns.Select(Cell))).Append("\r\n");
        foreach (var r in rows) sb.Append(string.Join(',', r.Select(Cell))).Append("\r\n");
        return sb.ToString();
    }

    public static string Cell(string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r') v = "'" + v;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}

// ---- Builds the answer card from the existing chat response ----

public static class AnswerBuilder
{
    public const string LibraryLabel = "Documentation, not your tenant";

    public static AdvisorAnswer From(ChatResponse r, string requestType, DateTimeOffset now, string? scopeLabel)
    {
        var scope = string.IsNullOrWhiteSpace(scopeLabel) ? "Catalogue" : scopeLabel!;
        var blocks = new List<AnswerBlock>();
        var unknowns = new List<string>();
        var actions = new List<NextAction>();
        var evidence = new List<EvidenceItem>();
        var headline = r.Narrative?.Summary is { Length: > 0 } ns ? ns : r.Message;
        string status, confidence, type = requestType;
        string? label = null;

        if (r.Result is not null)
        {
            // A validated catalogue plan: always a change draft, built by the engine, not yet checked against live tenant detail.
            type = RequestTypes.ChangeDraft;
            status = AnswerStatus.Answered;
            confidence = Confidence.Likely;
            blocks.Add(new AnswerBlock("PolicyDraft", r.Result.Objective, Policy: r.Result));
            if (r.Steps is { Count: > 0 }) blocks.Add(new AnswerBlock("Steps", "Steps", r.Steps));
            evidence.Add(new EvidenceItem("Catalogue", $"Policy catalogue {r.CatalogueVersion} (draft until reviewed by a specialist)", now, scope,
                [], ["Built from the catalogue and tenant summary counts, not from live user-level records."]));
            unknowns.Add("Nothing has been changed in your tenant. An administrator must approve and apply every change.");
            actions.Add(new NextAction("Send for approval", "draft", r.Result.ScenarioId));
        }
        else if (r.ClarifyingQuestion is { Length: > 0 })
        {
            status = AnswerStatus.NeedsClarification;
            confidence = Confidence.Unknown;
            headline = r.ClarifyingQuestion;
        }
        else if (r.Intent == LlmIntents.OutOfScope)
        {
            status = AnswerStatus.Unsupported;
            confidence = Confidence.Unknown;
            if (!string.IsNullOrWhiteSpace(r.Notice)) unknowns.Add(r.Notice!);
            foreach (var s in (r.SupportedScenarios ?? []).Take(3)) actions.Add(new NextAction(s.Chip, "ask", s.Prompt));
        }
        else
        {
            // Library answer from the agent: documentation, not tenant evidence.
            type = RequestTypes.General;
            status = AnswerStatus.Answered;
            confidence = Confidence.Unknown;
            label = LibraryLabel;
            if (r.Steps is { Count: > 0 }) blocks.Add(new AnswerBlock("Steps", "Steps", r.Steps));
            evidence.Add(new EvidenceItem("Documentation", "Curated Microsoft guidance library", now, "Not specific to your tenant",
                [], ["Describes how the product works in general. It does not say what is configured in your tenant."]));
        }

        if (r.Sources is { Count: > 0 }) blocks.Add(new AnswerBlock("Links", "Microsoft documentation", Links: r.Sources));
        return new AdvisorAnswer(type, status, headline, confidence, evidence, blocks, unknowns, actions, new AnswerContext(Scenario: r.Result?.ScenarioId), label);
    }

    /// <summary>
    /// Answer for a question that needs live user-level evidence. It never reaches the AI. The reason says exactly why nothing was read,
    /// so "not switched on" is never confused with "no results".
    /// </summary>
    public static AdvisorAnswer UserLevelUnavailable(string requestType, bool featureOn, DateTimeOffset now)
    {
        var why = featureOn
            ? "Reading user-level records for this kind of question is not available in this version yet. It is being added step by step."
            : "User-level evidence (names, sign-ins, devices) is switched off. A Product Owner must approve it before the Advisor can read it.";
        return new AdvisorAnswer(
            requestType, AnswerStatus.Unsupported,
            "I can't answer this from your tenant yet, so I won't guess.",
            Confidence.Unknown,
            [new EvidenceItem("Tenant", "No records were read", now, "None", [], [why])],
            [],
            [why, "A general answer from documentation would not tell you what is true in your tenant, so none is given."],
            [new NextAction("Ask how a policy works", "ask", "How does Conditional Access work?"),
             new NextAction("Draft a policy change", "ask", "Require MFA for all administrators")],
            new AnswerContext());
    }
}
