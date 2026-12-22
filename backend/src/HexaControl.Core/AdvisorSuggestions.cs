namespace HexaControl.Core;

/// <summary>A proactive "start here" card for the advisor, derived from the tenant's current priorities.</summary>
public sealed record AdvisorSuggestion(string ScenarioId, string Title, string Why, string Prompt, string Severity);

/// <summary>
/// Deterministic (no LLM): maps the live top priorities to the supported scenarios by keyword, so the advisor can open with
/// what actually needs attention. The prompt is the catalogue's own prompt text, so it always resolves.
/// </summary>
public static class AdvisorSuggestions
{
    // Most specific first. A priority maps to the first scenario whose keywords it mentions.
    private static readonly (string Scenario, string[] Keys)[] Map =
    [
        ("PA-04", ["legacy auth", "legacy authentication", "basic auth"]),
        ("PA-02", ["privileged", "admin", "mfa", "pim", "role assignment"]),
        ("PA-05", ["non-compliant", "noncompliant", "compliance", "device"]),
        ("PA-06", ["label", "sensitivity"]),
        ("PA-03", ["sharing", "guest", "external"]),
        ("PA-01", ["dlp", "data loss", "exfiltrat", "ai data", "ai app", "ai destination", "unsanctioned"]),
    ];

    public static IReadOnlyList<AdvisorSuggestion> Build(Posture posture, IReadOnlyList<ScenarioInfo> scenarios, int max = 3)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<AdvisorSuggestion>();
        foreach (var p in posture.Priorities.OrderBy(x => x.Severity == "Critical" ? 0 : 1))
        {
            var text = $"{p.Title} {p.Detail}".ToLowerInvariant();
            var hit = Map.FirstOrDefault(m => m.Keys.Any(text.Contains));
            if (hit.Scenario is null || !used.Add(hit.Scenario)) continue;
            var sc = scenarios.FirstOrDefault(s => s.ScenarioId.Equals(hit.Scenario, StringComparison.OrdinalIgnoreCase));
            if (sc is null) continue;
            list.Add(new AdvisorSuggestion(sc.ScenarioId, Trim(p.Title, 160), Trim(p.Detail, 240), sc.Prompt, p.Severity));
            if (list.Count == max) break;
        }
        return list;
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n];
}
