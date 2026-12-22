using System.Text.RegularExpressions;

namespace HexaControl.Core;

/// <summary>
/// A website or domain, validated strictly. Only a plain host name gets through: no user info, no port, no IP address, no path.
/// Everything that reaches a draft, an approval package or a Defender step goes through here first.
/// </summary>
public static class DomainName
{
    private static readonly Regex Label = new(@"^(?!-)[a-z0-9-]{1,63}(?<!-)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Tld = new(@"^(?:[a-z]{2,63}|xn--[a-z0-9-]{2,59})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Core Microsoft services. Blocking these can stop sign-in or Microsoft 365 for everyone, so no draft is offered. Not exhaustive.</summary>
    private static readonly string[] Protected =
    [
        "microsoftonline.com", "microsoft.com", "office.com", "office365.com", "microsoft365.com", "live.com", "outlook.com",
        "windows.net", "windows.com", "azure.com", "azureedge.net", "sharepoint.com", "onmicrosoft.com", "msauth.net", "msftauth.net", "msauthimages.net",
    ];

    /// <summary>Host name from a bare domain or a URL. <paramref name="hadPath"/> is true when a path or query was given and dropped.</summary>
    public static bool TryParse(string? input, out string domain, out bool hadPath)
    {
        domain = ""; hadPath = false;
        var s = (input ?? "").Trim();
        if (s.Length is 0 or > 2048) return false;
        var scheme = Regex.Match(s, @"^(https?)://", RegexOptions.IgnoreCase);
        if (scheme.Success) s = s[scheme.Length..];
        else if (s.Contains("://")) return false;
        var cut = s.IndexOfAny(['/', '?', '#']);
        if (cut >= 0) { hadPath = cut < s.Length - 1 || s[cut] != '/'; s = s[..cut]; }
        if (s.Contains('@')) return false;
        var colon = s.IndexOf(':');
        if (colon >= 0) { if (!int.TryParse(s[(colon + 1)..], out var port) || port is < 1 or > 65535) return false; s = s[..colon]; }
        s = s.TrimEnd('.').ToLowerInvariant();
        if (s.Length is 0 or > 253) return false;
        var labels = s.Split('.');
        if (labels.Length < 2 || !labels.All(l => Label.IsMatch(l)) || !Tld.IsMatch(labels[^1])) return false;
        domain = s;
        return true;
    }

    public static bool IsProtected(string domain) => Protected.Any(p => domain == p || domain.EndsWith("." + p, StringComparison.Ordinal));

    private static readonly Regex InText = new(
        @"(?<![\w@.\-])(?:https?://)?(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:[a-z]{2,63}|xn--[a-z0-9-]{2,59})(?::\d{1,5})?(?:/[^\s<>""')\]]*)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The first website or domain written in a message, if it is valid.</summary>
    public static bool TryFind(string? text, out string domain, out bool hadPath)
    {
        domain = ""; hadPath = false;
        foreach (Match m in InText.Matches(text ?? ""))
            if (TryParse(m.Value, out domain, out hadPath)) return true;
        return false;
    }
}

/// <summary>
/// Phase 5: "Block example.com". A guided, deterministic flow (the AI is never called): it asks which devices, whether the goal is
/// opening the site or uploading data, and how strict to start, then returns a draft for the catalogue scenario with the checks that
/// must pass before anyone applies it. No indicator is created and nothing is read from the tenant.
/// </summary>
public static class UrlBlock
{
    public const string ScenarioId = "PA-11";
    public const string Topic = "urlblock";
    public const string Access = "access";
    public const string Upload = "upload";
    public const string GoalAccessChoice = "Stop people opening it";
    public const string GoalUploadChoice = "Stop sensitive files being uploaded to it";

    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex BlockVerb = new(@"\b(block|blocking|deny|ban|prohibit|restrict|prevent|stop)\b", O);
    private static readonly Regex SiteWord = new(@"\b(web\s?sites?|domains?|urls?|sites?)\b", O);
    private static readonly Regex UploadGoal = new(@"\b(upload\w*|sensitive|dlp|data\s+loss|leak\w*|exfiltrat\w*|documents?|files?|paste|copy)\b", O);
    private static readonly Regex AccessGoal = new(@"\b(open\w*|access\w*|visit\w*|brows\w*|reach\w*|go(ing)?\s+to)\b", O);

    /// <summary>True for a request to block a site, and for the answers to this flow's questions.</summary>
    public static bool Applies(string message, string type, AnswerContext? ctx)
    {
        if (type != RequestTypes.ChangeDraft) return false;
        if (ctx?.Topic == Topic) return true;
        return BlockVerb.IsMatch(message) && (DomainName.TryFind(message, out _, out _) || SiteWord.IsMatch(message));
    }

    public static ChatResponse Run(ChatRequest req, string message, AdvisorEngine engine, DateTimeOffset now)
    {
        var version = engine.CatalogueVersion;
        var cat = engine.Catalogue();
        var ctx = req.Context?.Topic == Topic ? req.Context : null;

        // A new domain in the message starts again; otherwise carry on with the one already chosen.
        string? domain = null; var hadPath = false;
        if (DomainName.TryFind(message, out var found, out var path)) { domain = found; hadPath = path; }
        else if (ctx?.Domain is { } c && DomainName.TryParse(c, out var cd, out _)) domain = cd;
        if (domain is not null && ctx?.Domain is { } prev && !string.Equals(prev, domain, StringComparison.OrdinalIgnoreCase)) ctx = null;

        string? scopeId = ctx?.ScopeId, modeId = ctx?.ModeId, goal = ctx?.Goal;
        if (goal is not (Access or Upload or null)) goal = null;
        if (scopeId is not null && cat.Scopes.All(s => s.Id != scopeId)) scopeId = null;
        if (modeId is not null && cat.Modes.All(m => m.Id != modeId)) modeId = null;

        // Answers typed or clicked this turn. Longest label wins, so "Audit only" is never read as "Audit → Warn → Block".
        var pickedScope = cat.Scopes.Where(s => message.Contains(s.Label, StringComparison.OrdinalIgnoreCase)).OrderByDescending(s => s.Label.Length).FirstOrDefault();
        if (pickedScope is not null) scopeId = pickedScope.Id;
        var pickedMode = cat.Modes.Where(m => message.Contains(m.Label, StringComparison.OrdinalIgnoreCase)).OrderByDescending(m => m.Label.Length).FirstOrDefault();
        if (pickedMode is not null) modeId = pickedMode.Id;
        var withoutDomain = DomainName.TryFind(message, out _, out _) ? Regex.Replace(message, @"\S*\.\S*", " ") : message;
        if (UploadGoal.IsMatch(withoutDomain)) goal = Upload;
        else if (AccessGoal.IsMatch(withoutDomain)) goal = Access;

        AnswerContext Ctx() => new(Topic: Topic, Domain: domain, Goal: goal, ScopeId: scopeId, ModeId: modeId, Scenario: ScenarioId);
        ChatResponse Ask(string question, string why, IEnumerable<NextAction> choices) => Clarify(version, new AdvisorAnswer(
            RequestTypes.ChangeDraft, AnswerStatus.NeedsClarification, question, Confidence.Unknown, [], [], [why], choices.Take(3).ToList(), Ctx()));

        if (domain is null)
            return Ask("Which website or domain do you want to block? For example example.com.",
                "A draft needs one exact website. Names without a domain (like \"social media\") cannot be turned into a block.", []);

        if (DomainName.IsProtected(domain))
            return Final(version, new AdvisorAnswer(RequestTypes.ChangeDraft, AnswerStatus.Unsupported,
                $"I won't draft a block for {domain}: it is a core Microsoft service, and blocking it can stop sign-in or Microsoft 365 for everyone.",
                Confidence.Unknown, [], [],
                ["Blocking a Microsoft service domain on company devices is almost never what is wanted. If you need to limit one app or one tenant, ask how to do that instead.",
                 "This list of protected domains is not complete, so review any block with a Microsoft specialist."],
                [new NextAction("Ask how to block a website", "ask", "Block a website")], Ctx()));

        if (goal == Upload)
            return Final(version, new AdvisorAnswer(RequestTypes.ChangeDraft, AnswerStatus.Answered,
                $"Stopping sensitive files from being uploaded to {domain} is a data-protection job (Microsoft Purview), not a website block. I have not drafted a block.",
                Confidence.Unknown, [], [],
                ["A website block would stop all use of the site, not only uploads of sensitive data. The data-protection route can allow the site and still stop sensitive files going to it."],
                [new NextAction("Protect data from public AI websites", "ask", cat.Scenarios.FirstOrDefault(s => s.ScenarioId == "PA-01")?.Prompt ?? "Protect Finance documents from public AI websites while allowing approved enterprise AI"),
                 new NextAction($"Block {domain} entirely instead", "ask", $"Stop people opening {domain}")], Ctx() with { Goal = Access }));

        if (scopeId is null)
            return Ask($"Which devices should the block of {domain} cover?",
                "Only devices onboarded to Defender for Endpoint can be covered. Devices that are not managed are not.",
                cat.Scopes.Select(s => new NextAction(s.Label, "ask", s.Label)));

        if (goal is null)
            return Ask($"What do you want to achieve for {domain}?", "A block and a data-protection control are different things, so the goal decides which one to draft.",
                [new NextAction(GoalAccessChoice, "ask", GoalAccessChoice), new NextAction(GoalUploadChoice, "ask", GoalUploadChoice)]);

        if (modeId is null)
            return Ask($"How strict should the block of {domain} be to start with?",
                "Starting with audit lets you see who visits the site before anyone is stopped.",
                cat.Modes.Select(m => new NextAction(m.Label, "ask", m.Label)));

        var result = engine.Analyse(new AdvisorRequest(ScenarioId, null, scopeId, modeId, domain), now);
        var scopeLabel = result.Scope.Label;
        var resp = new ChatResponse("deterministic", LlmIntents.Recommend, result.Objective, result, null, null, null, version);
        var answer = AnswerBuilder.From(resp, RequestTypes.ChangeDraft, now, scopeLabel);
        var unknowns = answer.Unknowns.ToList();
        unknowns.Add("None of the checks below were run. This version does not read these settings, so each one is unknown until someone checks it by hand.");
        unknowns.Add("The draft is pending validation by a Microsoft specialist. Menu names in the checks can differ slightly between portal versions.");
        if (hadPath) unknowns.Insert(0, "You gave a full address. Only the domain is blocked, because outside Microsoft Edge a single page cannot be blocked.");
        var blocks = answer.Blocks.ToList();
        blocks.Add(new AnswerBlock("Table", "Before anyone applies this: checks", Table: new TableData(CheckColumns, Checks(domain), Checks(domain).Count)));
        answer = answer with { Blocks = blocks, Unknowns = unknowns, Context = Ctx() };
        return resp with { Answer = answer };
    }

    private static readonly IReadOnlyList<string> CheckColumns = ["Check", "Status", "How to check it by hand"];

    public static IReadOnlyList<IReadOnlyList<string>> Checks(string domain) =>
    [
        ["Defender for Endpoint licence (Plan 1 or 2)", "Unknown", "Microsoft 365 admin center > Billing > Licenses: look for Defender for Endpoint, or a Microsoft 365 E5 or Business Premium licence."],
        ["Microsoft Defender Antivirus in active mode", "Unknown", "Microsoft Defender portal > Assets > Devices: open a test device and check the antivirus state."],
        ["Network protection in block mode", "Unknown", "Intune admin center > Endpoint security > Attack surface reduction: the network protection setting should be on (block)."],
        ["SmartScreen for Microsoft Edge", "Unknown", "Intune admin center > Devices > Configuration: the Edge policy for Microsoft Defender SmartScreen should be on."],
        ["Custom network indicators turned on", "Unknown", "Microsoft Defender portal > Settings > Endpoints > General > Advanced features: Custom network indicators."],
        ["Devices onboarded to Defender for Endpoint", "Unknown", "Microsoft Defender portal > Assets > Devices: every device in scope should be listed and recently active."],
        [$"An existing indicator for {domain}", "Unknown", $"Microsoft Defender portal > Settings > Endpoints > Rules > Indicators > URLs/Domains: search for {domain}."],
    ];

    private static ChatResponse Clarify(string version, AdvisorAnswer a) =>
        new("deterministic", LlmIntents.Clarify, "", null, a.Headline, null, null, version, Answer: a);

    private static ChatResponse Final(string version, AdvisorAnswer a) =>
        new("deterministic", LlmIntents.Answer, a.Headline, null, null, null, null, version, Answer: a);
}
