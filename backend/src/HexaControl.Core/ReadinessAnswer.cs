using System.Text.RegularExpressions;

namespace HexaControl.Core;

/// <summary>What a plan needs before it can be enforced, straight from the catalogue. No target needed, so it works for every scenario.</summary>
public sealed record ReadinessBasis(string ScenarioId, string Chip, string Objective, int? CatalogueScore, string? Status, IReadOnlyList<(string Workload, string Prerequisite)> Prerequisites);

/// <summary>
/// "Is my tenant ready to enforce this?" Reuses the Readiness page's checks for the chosen plan. A prerequisite is only called
/// ready, partly ready or not ready when a readiness row clearly names it; everything else is shown as Unknown. Deterministic, no AI.
/// </summary>
public static class ReadinessAnswer
{
    public const string Topic = "readiness";
    private static readonly Regex Question = new(
        @"\b(is|are)\s+(my|our|the)\s+(tenant|environment|organi[sz]ation)\s+ready\b|\bready\s+to\s+(enforce|apply|deploy|turn\s+on|roll\s*out|switch\s+on|block)\b|\breadiness\s+(for|of|to)\b|\bcan\s+we\s+(safely\s+)?(enforce|turn\s+on|apply)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsQuestion(string message) => Question.IsMatch(message ?? "");

    private static string StateWord(string readiness) => readiness switch
    {
        "Ready" => "Ready", "Partial" => "Partly ready", "Checking" => "Not validated yet", "" => "Unknown", var o => o,
    };

    public static ChatResponse Run(string message, AnswerContext? ctx, AdvisorEngine engine, ReadinessReport report, DateTimeOffset now)
    {
        var version = engine.CatalogueVersion;
        var cat = engine.Catalogue();
        // The plan comes from what was just discussed (context), or from a plan named in the question. Never guessed.
        var id = cat.Scenarios.Where(s => message.Contains(s.Chip, StringComparison.OrdinalIgnoreCase) || message.Contains(s.ScenarioId, StringComparison.OrdinalIgnoreCase))
                     .Select(s => s.ScenarioId).FirstOrDefault()
                 ?? (ctx?.Scenario is { } c && cat.Scenarios.Any(s => s.ScenarioId == c) ? c : null);

        AnswerContext Ctx() => new(Topic: Topic, Scenario: id, Domain: ctx?.Domain);
        if (id is null)
        {
            var ask = new AdvisorAnswer(RequestTypes.TenantQuery, AnswerStatus.NeedsClarification, "Ready to enforce which plan?", Confidence.Unknown, [], [],
                ["Readiness depends on what the plan needs, so I will not answer for a plan I have not been told about."],
                cat.Scenarios.Take(3).Select(s => new NextAction(s.Chip, "ask", $"Is my tenant ready to enforce {s.Chip}?")).ToList(), Ctx());
            return new ChatResponse("deterministic", LlmIntents.Clarify, "", null, ask.Headline, null, null, version, Answer: ask);
        }

        var basis = engine.ReadinessFor(id);
        var rows = new List<IReadOnlyList<string>>();
        foreach (var (workload, prerequisite) in basis.Prerequisites.Distinct())
        {
            var hit = report.Rows.FirstOrDefault(r => r.Capability.Length > 2 && prerequisite.Contains(r.Capability, StringComparison.OrdinalIgnoreCase));
            rows.Add([prerequisite, hit is null ? "Unknown" : StateWord(hit.Readiness), hit is null ? "No readiness check covers this yet. Check it by hand." : $"{hit.Capability}: {hit.ObservedState}"]);
        }
        int Count(string s) => rows.Count(r => r[1] == s);
        var ready = Count("Ready"); var partly = Count("Partly ready"); var notValidated = Count("Not validated yet");
        var unknown = rows.Count - ready - partly - notValidated - Count("Not ready");
        var headline = rows.Count == 0
            ? "This plan lists no prerequisites, so there is nothing to check before it is enforced."
            : $"Of {rows.Count} things this plan needs, {ready} {(ready == 1 ? "is" : "are")} ready, {partly} partly ready, {notValidated} not validated yet and {unknown} could not be checked.";

        var blocks = new List<AnswerBlock>();
        if (rows.Count > 0)
            blocks.Add(new AnswerBlock("Table", "What this plan needs", Table: new TableData(["Needs", "Status", "Evidence"], rows, rows.Count)));
        var tenant = report.Rows.Select(r => (IReadOnlyList<string>)[r.Capability, StateWord(r.Readiness), r.ObservedState, r.Action]).ToList();
        blocks.Add(new AnswerBlock("Table", "Tenant readiness today", Table: new TableData(["Capability", "Status", "Observed", "Next step"], tenant, tenant.Count)));

        var unknowns = new List<string>();
        if (!report.Validated) unknowns.Add("The readiness checks have not been run yet, so nothing is confirmed ready. Run them on the Readiness page.");
        if (unknown > 0) unknowns.Add($"{unknown} of the needs have no readiness check yet. They are shown as Unknown, not as ready.");
        if (basis.CatalogueScore is null) unknowns.Add("No readiness percentage is given for this plan: its content is still a draft pending specialist review.");
        if (basis.Status is not null) unknowns.Add("The plan itself is a draft pending validation by a Microsoft specialist.");

        var evidence = new List<EvidenceItem> { new("Readiness", "Readiness page checks (read-only)", now, "Tenant-wide, not specific to a group", [],
            ["Readiness is tenant-wide. It does not say whether a particular group or device is ready."]) };
        var actions = new List<NextAction> { new("Show the plan", "ask", cat.Scenarios.First(x => x.ScenarioId == id).Prompt) };
        var answer = new AdvisorAnswer(RequestTypes.TenantQuery, AnswerStatus.Answered, headline,
            report.Validated && unknown == 0 ? Confidence.Confirmed : Confidence.Likely, evidence, blocks, unknowns, actions, Ctx());
        return new ChatResponse("deterministic", LlmIntents.Answer, headline, null, null, null, null, version, Answer: answer);
    }
}
