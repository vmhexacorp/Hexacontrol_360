using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace HexaControl.Core;

// ---- Configuration ----

public static class AdvisorLlmModes
{
    public const string Deterministic = "Deterministic";
    public const string Llm = "Llm";
    public const string LlmWithFallback = "LlmWithFallback";
}

/// <summary>Bound from the "AdvisorLlm" config section. Default is Deterministic, so the LLM ships dark.</summary>
public sealed class AdvisorLlmOptions
{
    public string Mode { get; set; } = AdvisorLlmModes.Deterministic;
    public string? Endpoint { get; set; }
    public string Deployment { get; set; } = "gpt-5";
    public string ApiVersion { get; set; } = "2025-04-01-preview";
    public bool UseManagedIdentity { get; set; } = true;
    /// <summary>Only when UseManagedIdentity is false. Supply from Key Vault or user-secrets, never appsettings.json.</summary>
    public string? ApiKey { get; set; }
    public int MaxOutputTokens { get; set; } = 1500;
    /// <summary>Second call: model writes the tailored narrative for the engine's recommendation. Reasoning tokens count here.</summary>
    public int MaxNarrationTokens { get; set; } = 3000;
    public bool NarrateRecommendations { get; set; } = true;
    /// <summary>Narration call (writing quality). gpt-5 accepts minimal, low, medium, high.</summary>
    public string ReasoningEffort { get; set; } = "low";
    /// <summary>Scenario-selection call is a classification: minimal reasoning keeps it fast.</summary>
    public string SelectionReasoningEffort { get; set; } = "minimal";
    public int TimeoutSeconds { get; set; } = 45;
    public int MaxInputChars { get; set; } = 2000;
    public int MaxHistoryTurns { get; set; } = 6;
    public int DailyTokenCapPerUser { get; set; } = 50_000;

    /// <summary>Tool-using agent (read-only tenant tools). Ships dark; needs Mode != Deterministic. Any failure falls back to the select-and-narrate path.</summary>
    public bool AgentEnabled { get; set; }
    public int AgentMaxSteps { get; set; } = 5;
    /// <summary>Reasoning tokens count here, so this is larger than the selection budget.</summary>
    public int AgentMaxOutputTokens { get; set; } = 4000;
    public string AgentReasoningEffort { get; set; } = "low";
    public int AgentTimeoutSeconds { get; set; } = 90;
    public int AgentToolResultMaxChars { get; set; } = 6000;
}

// ---- Chat contract ----

public sealed record ChatTurn(string Role, string Content);
public sealed record ChatRequest(string? Message, string? Scope, string? Mode, IReadOnlyList<ChatTurn>? History);

/// <summary>
/// Source is "llm" (model picked the scenario, engine built the result), "fallback" (LLM unavailable or rejected,
/// deterministic result) or "deterministic". Result is always engine output; Message is the only model-written text.
/// </summary>
public sealed record ChatResponse(
    string Source, string Intent, string Message, AdvisorResult? Result, string? ClarifyingQuestion,
    string? Notice, IReadOnlyList<ScenarioInfo>? SupportedScenarios, string CatalogueVersion,
    AdvisorNarrative? Narrative = null, IReadOnlyList<string>? Steps = null,
    string? Tier = null, IReadOnlyList<GuidanceSource>? Sources = null);

/// <summary>How much to trust an agent answer. "validated": built from a catalogue scenario. "ai-suggested": from the guidance library only. "general": neither.</summary>
public static class AnswerTiers
{
    public const string Validated = "validated";
    public const string AiSuggested = "ai-suggested";
    public const string General = "general";
}

/// <summary>Model-written explanation of an engine result. Items are keyed by catalogue controlId; validated by NarrativeGuard.</summary>
public sealed record NarrativeItem(string ControlId, string Text);
public sealed record AdvisorNarrative(string Summary, IReadOnlyList<NarrativeItem> Items, IReadOnlyList<string> Risks, IReadOnlyList<string> NextSteps);

// ---- LLM port (implemented in Infrastructure) ----

/// <summary>What the model may answer. ScenarioId must come from the catalogue list it was given.</summary>
public sealed record LlmSelection(string Intent, string? ScenarioId, string Summary, string? ClarifyingQuestion, int TotalTokens);

public sealed record LlmPrompt(
    string UserMessage, IReadOnlyList<ChatTurn> History, IReadOnlyList<ScenarioInfo> Scenarios,
    ScopeOption Scope, ModeOption Mode, string CatalogueVersion);

public sealed record LlmNarration(string Summary, IReadOnlyList<NarrativeItem> Items, IReadOnlyList<string> Risks, IReadOnlyList<string> NextSteps, int TotalTokens);

/// <summary>Everything the narrator may talk about: the verified engine result plus aggregate tenant facts. Nothing else.</summary>
public sealed record NarrationPrompt(
    string UserMessage, IReadOnlyList<ChatTurn> History, AdvisorResult Result, IReadOnlyList<string> TenantFacts);

public interface IAdvisorLlm
{
    Task<LlmSelection> SelectAsync(LlmPrompt prompt, CancellationToken ct);
    Task<LlmNarration> NarrateAsync(NarrationPrompt prompt, CancellationToken ct);
}

public static class NarrationContext
{
    /// <summary>The exact grounding text sent to the model. NarrativeGuard checks the model's numbers against this same text.</summary>
    public static string Render(NarrationPrompt p)
    {
        var r = p.Result;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Scenario {r.ScenarioId}: {r.Objective}");
        sb.AppendLine($"Scope: {r.Scope.Label}; users in scope: {r.Scope.Users}" +
            (r.Scope.DevicesReady is { } dr ? $"; devices ready: {dr}; devices needing remediation: {r.Scope.DevicesNeedingRemediation}" : "; device split: not available"));
        sb.AppendLine($"Enforcement mode: {r.EnforcementMode.Label}");
        sb.AppendLine("Readiness: " + (r.Readiness.Score is { } sc ? $"{sc}%" : "pending SME validation") +
            $"; prerequisites: {r.Readiness.Prerequisites}; policy conflicts: {r.Readiness.Conflicts}");
        sb.AppendLine("Controls:");
        foreach (var rec in r.Recommendations)
        {
            sb.AppendLine($"- controlId {rec.ControlId} ({rec.Workload}): {rec.Action}");
            foreach (var pre in rec.Prerequisites) sb.AppendLine($"  prerequisite: {pre}");
        }
        if (r.Conflicts.Count > 0) sb.AppendLine("Conflicts: " + string.Join("; ", r.Conflicts));
        sb.AppendLine("Rollout stages: " + string.Join(" -> ", r.Rollout.Select(x => $"{x.Stage} ({x.Detail})")));
        if (p.TenantFacts.Count > 0) sb.AppendLine("Tenant facts (aggregates):\n" + string.Join("\n", p.TenantFacts.Select(f => "- " + f)));
        if (r.Status is not null) sb.AppendLine("Content status: draft pending Microsoft SME validation.");
        return sb.ToString();
    }
}

/// <summary>
/// Hallucination guard for model-written narrative. Keeps only items for controlIds the engine returned, trims lengths,
/// and rejects the whole narrative if it contains any number that is not in the grounding text, the user's words or history.
/// </summary>
public static class NarrativeGuard
{
    private static readonly System.Text.RegularExpressions.Regex Numbers = new(@"\d[\d,]*(?:\.\d+)?", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly Dictionary<string, int> Small = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8,
        ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15,
        ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40,
        ["fifty"] = 50, ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90,
    };

    // "one hundred thirteen", "twenty-five", "two thousand": a run of number words, joined by space, hyphen or "and".
    private static readonly System.Text.RegularExpressions.Regex Words = new(
        @"\b(?:" + string.Join("|", Small.Keys) + @"|hundred|thousand)(?:(?:[\s-]+(?:and[\s-]+)?)(?:" + string.Join("|", Small.Keys) + @"|hundred|thousand))*\b",
        System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static string WordsToDigits(string run)
    {
        int total = 0, cur = 0;
        foreach (var w in run.Split([' ', '-', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (w.Equals("and", StringComparison.OrdinalIgnoreCase)) continue;
            if (w.Equals("hundred", StringComparison.OrdinalIgnoreCase)) cur = (cur == 0 ? 1 : cur) * 100;
            else if (w.Equals("thousand", StringComparison.OrdinalIgnoreCase)) { total += (cur == 0 ? 1 : cur) * 1000; cur = 0; }
            else cur += Small[w];
        }
        return (total + cur).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Digits and spelled-out numbers ("thirteen", "one hundred thirteen"), normalised to digit strings. A lone "one" is treated as a pronoun.</summary>
    private static HashSet<string> Tokens(string text)
    {
        var set = Numbers.Matches(text).Select(m => m.Value.TrimEnd(',', '.').Replace(",", "")).ToHashSet(StringComparer.Ordinal);
        foreach (System.Text.RegularExpressions.Match m in Words.Matches(text))
            if (!m.Value.Equals("one", StringComparison.OrdinalIgnoreCase)) set.Add(WordsToDigits(m.Value));
        return set;
    }

    /// <summary>First number in <paramref name="text"/> that is absent from <paramref name="allowedSource"/>, or null when all are grounded.</summary>
    public static string? FirstUngroundedNumber(string text, string allowedSource)
    {
        var allowed = Tokens(allowedSource);
        return Tokens(text).FirstOrDefault(t => !allowed.Contains(t));
    }

    public static AdvisorNarrative? Validate(LlmNarration n, NarrationPrompt p, out string? rejection)
    {
        rejection = null;
        var allowed = Tokens(NarrationContext.Render(p) + "\n" + p.UserMessage + "\n" + string.Join("\n", p.History.Select(h => h.Content)));
        var valid = p.Result.Recommendations.Select(r => r.ControlId).ToHashSet(StringComparer.Ordinal);

        static string Cap(string s, int max) { s = s.Trim(); return s.Length <= max ? s : s[..max].TrimEnd() + "…"; }
        var items = n.Items.Where(i => valid.Contains(i.ControlId) && !string.IsNullOrWhiteSpace(i.Text))
            .GroupBy(i => i.ControlId).Select(g => new NarrativeItem(g.Key, Cap(g.First().Text, 900))).ToList();
        var risks = n.Risks.Where(x => !string.IsNullOrWhiteSpace(x)).Take(4).Select(x => Cap(x, 350)).ToList();
        var steps = n.NextSteps.Where(x => !string.IsNullOrWhiteSpace(x)).Take(5).Select(x => Cap(x, 350)).ToList();
        var summary = Cap(n.Summary ?? "", 1200);
        if (summary.Length == 0) { rejection = "empty summary"; return null; }

        var all = new[] { summary }.Concat(items.Select(i => i.Text)).Concat(risks).Concat(steps);
        var stray = all.SelectMany(Tokens).FirstOrDefault(t => !allowed.Contains(t));
        if (stray is not null) { rejection = "ungrounded number"; return null; }
        return new AdvisorNarrative(summary, items, risks, steps);
    }
}

public static class LlmIntents
{
    public const string Recommend = "recommend";
    public const string Clarify = "clarify";
    public const string OutOfScope = "out_of_scope";
    public const string Answer = "answer";
}

public sealed class DailyTokenCapExceededException(string message) : Exception(message);

// ---- Orchestrator ----

/// <summary>
/// Conversational front door to the deterministic engine. The model only chooses a catalogue scenarioId (or asks a
/// question / declines) and writes a short summary. Everything structured in the result comes from AdvisorEngine.
/// Any model failure or invalid answer falls back to the deterministic path (unless Mode=Llm, which surfaces the error).
/// </summary>
public sealed class AdvisorChatService(
    DemoService demo, AdvisorLlmOptions options, TimeProvider clock, ILogger<AdvisorChatService> log, IAdvisorLlm? llm = null,
    AdvisorAgent? agent = null)
{
    private readonly ConcurrentDictionary<string, (DateOnly Day, int Tokens)> _usage = new();

    public bool LlmEnabled => llm is not null && options.Mode != AdvisorLlmModes.Deterministic;

    public async Task<ChatResponse> ChatAsync(ChatRequest req, string userId, CancellationToken ct)
    {
        var message = (req.Message ?? "").Trim();
        if (message.Length == 0) throw new ArgumentException("Message is required.");
        if (message.Length > options.MaxInputChars) throw new ArgumentException($"Message is longer than {options.MaxInputChars} characters.");

        var engine = await demo.AdvisorAsync(ct);
        var version = engine.CatalogueVersion;
        var advisorReq = new AdvisorRequest(null, message, req.Scope, req.Mode);

        if (!LlmEnabled) return Deterministic(engine, advisorReq, "deterministic", null);

        try
        {
            EnforceDailyCap(userId);
            var catalogue = engine.Catalogue();
            var scope = catalogue.Scopes.FirstOrDefault(s => s.Id == req.Scope) ?? catalogue.Scopes[0];
            var mode = catalogue.Modes.FirstOrDefault(m => m.Id == req.Mode) ?? catalogue.Modes[0];
            if (req.Scope is not null && scope.Id != req.Scope) throw new ArgumentException($"Unknown scope '{req.Scope}'.");
            if (req.Mode is not null && mode.Id != req.Mode) throw new ArgumentException($"Unknown mode '{req.Mode}'.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));

            var history = (req.History ?? [])
                .Where(t => t.Role is "user" or "assistant" && !string.IsNullOrWhiteSpace(t.Content))
                .TakeLast(options.MaxHistoryTurns)
                .Select(t => new ChatTurn(t.Role, Truncate(t.Content, options.MaxInputChars)))
                .ToList();

            // Tool-using agent first. Its answer is guard-checked; any failure falls through to the guarded select-and-narrate path below.
            if (agent is not null && options.AgentEnabled)
            {
                try
                {
                    using var agentTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    agentTimeout.CancelAfter(TimeSpan.FromSeconds(options.AgentTimeoutSeconds));
                    var a = await agent.RunAsync(message, history, scope.Id, mode.Id, () => EnforceDailyCap(userId), t => RecordUsage(userId, t), agentTimeout.Token);
                    if (a is not null) return AgentResponse(a, version);
                }
                catch (Exception e) when (e is not (ArgumentException or DailyTokenCapExceededException)
                                          && !(e is OperationCanceledException && ct.IsCancellationRequested))
                {
                    // Outcome and exception type only (NFR-06): never the prompt, tool output or completion.
                    log.LogWarning("Advisor agent failed ({Reason}); user={UserHash}; falling back", e.GetType().Name, Hash(userId));
                }
            }

            var sel = await llm!.SelectAsync(new LlmPrompt(message, history, catalogue.Scenarios, scope, mode, version), timeout.Token);
            RecordUsage(userId, sel.TotalTokens);

            var summary = Truncate(sel.Summary ?? "", 1200);
            switch (sel.Intent)
            {
                case LlmIntents.Recommend:
                    // Validator: the id must exist in the catalogue. The engine rebuilds every structured field.
                    var scenario = catalogue.Scenarios.FirstOrDefault(s => s.ScenarioId.Equals(sel.ScenarioId, StringComparison.OrdinalIgnoreCase))
                        ?? throw new LlmRejectedException($"Model returned unknown scenarioId '{sel.ScenarioId}'.");
                    var result = engine.Analyse(advisorReq with { ScenarioId = scenario.ScenarioId }, clock.GetUtcNow());
                    var narrative = await TryNarrateAsync(message, history, result, userId, ct);
                    return new ChatResponse("llm", LlmIntents.Recommend,
                        summary.Length > 0 ? summary : result.Objective, result, null, null, null, version, narrative);
                case LlmIntents.Clarify when !string.IsNullOrWhiteSpace(sel.ClarifyingQuestion):
                    return new ChatResponse("llm", LlmIntents.Clarify, summary, null, Truncate(sel.ClarifyingQuestion!, 500), null, null, version);
                case LlmIntents.OutOfScope:
                    return new ChatResponse("llm", LlmIntents.OutOfScope,
                        summary.Length > 0 ? summary : "I can only advise on the scenarios the catalogue covers.",
                        null, null, "Outside the supported catalogue. Choose one of the supported scenarios.", catalogue.Scenarios, version);
                default:
                    throw new LlmRejectedException($"Model returned unusable intent '{sel.Intent}'.");
            }
        }
        catch (Exception e) when (e is ArgumentException or DailyTokenCapExceededException
                                  || (e is OperationCanceledException && ct.IsCancellationRequested))
        {
            throw;   // caller errors, usage caps and client disconnects are not LLM failures
        }
        catch (Exception e)
        {
            // Never log the prompt or completion (NFR-06): outcome and exception type only.
            log.LogWarning("Advisor LLM call failed ({Reason}); user={UserHash}; mode={Mode}",
                e.GetType().Name, Hash(userId), options.Mode);
            if (options.Mode == AdvisorLlmModes.Llm) throw;
            return Deterministic(engine, advisorReq, "fallback", "The AI assistant was unavailable, so the deterministic advisor answered.");
        }
    }

    /// <summary>
    /// Second model call: tailored explanation of the engine's result. Never fatal: on any failure or guard rejection
    /// the answer is still the validated catalogue result, just without a narrative.
    /// </summary>
    private async Task<AdvisorNarrative?> TryNarrateAsync(string message, IReadOnlyList<ChatTurn> history, AdvisorResult result, string userId, CancellationToken ct)
    {
        if (!options.NarrateRecommendations) return null;
        try
        {
            EnforceDailyCap(userId);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            var prompt = new NarrationPrompt(message, history, result, await TenantFactsFor(result, ct));
            var n = await llm!.NarrateAsync(prompt, timeout.Token);
            RecordUsage(userId, n.TotalTokens);
            var guarded = NarrativeGuard.Validate(n, prompt, out var why);
            if (guarded is null) log.LogWarning("Advisor narrative rejected ({Reason}); user={UserHash}", why, Hash(userId));
            return guarded;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning("Advisor narration failed ({Reason}); user={UserHash}", e.GetType().Name, Hash(userId));
            return null;
        }
    }

    /// <summary>Aggregate posture facts (counts, percentages) for the workloads the recommendation touches. No identities.</summary>
    private async Task<IReadOnlyList<string>> TenantFactsFor(AdvisorResult result, CancellationToken ct)
    {
        var posture = await demo.PostureAsync(ct);
        var touched = result.Recommendations.Select(r => r.Workload).ToList();
        return posture.Workloads
            .Where(w => touched.Any(t => t.Contains(w.Label, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(w => w.Facts.Select(f => $"{w.Label}: {f}"))
            .ToList();
    }

    private static ChatResponse AgentResponse(AgentResult a, string version)
    {
        var text = Truncate(a.Text, 3000);
        var clarify = a.Plan is null && text.EndsWith('?') && text.Length <= 500;
        var intent = a.Plan is not null ? LlmIntents.Recommend : clarify ? LlmIntents.Clarify : LlmIntents.Answer;
        var tier = a.Plan is not null ? AnswerTiers.Validated : a.Sources.Count > 0 ? AnswerTiers.AiSuggested : AnswerTiers.General;
        return new ChatResponse("agent", intent, clarify ? "" : text, a.Plan, clarify ? text : null, null, null, version, null, a.Steps, tier, a.Sources);
    }

    private ChatResponse Deterministic(AdvisorEngine engine, AdvisorRequest req, string source, string? notice)
    {
        var version = engine.CatalogueVersion;
        try
        {
            var r = engine.Analyse(req, clock.GetUtcNow());
            return new ChatResponse(source, LlmIntents.Recommend, r.Objective, r, null, notice, null, version);
        }
        catch (UnsupportedScenarioException e)
        {
            return new ChatResponse(source, LlmIntents.OutOfScope, e.Message, null, null,
                notice ?? "Outside the supported catalogue. Choose one of the supported scenarios.", e.Supported, version);
        }
    }

    private void EnforceDailyCap(string userId)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (_usage.TryGetValue(userId, out var u) && u.Day == today && u.Tokens >= options.DailyTokenCapPerUser)
            throw new DailyTokenCapExceededException("Daily AI usage limit reached.");
    }

    private void RecordUsage(string userId, int tokens)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        _usage.AddOrUpdate(userId, (today, tokens), (_, u) => u.Day == today ? (today, u.Tokens + tokens) : (today, tokens));
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..8];
}

public sealed class LlmRejectedException(string message) : Exception(message);
