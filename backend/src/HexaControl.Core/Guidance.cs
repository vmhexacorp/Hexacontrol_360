using System.Text.RegularExpressions;

namespace HexaControl.Core;

/// <summary>One curated Microsoft guidance entry. Written and link-checked by people; the AI can search it but never edits it.</summary>
public sealed record GuidanceEntry(
    string Id, string Product, string Title, string Url, string Summary, IReadOnlyList<string> Keywords,
    string ReviewStatus, string? LastChecked = null);

/// <summary>What the app shows as a citation. Always comes from the index, never from model text.</summary>
public sealed record GuidanceSource(string Id, string Title, string Url);

/// <summary>
/// Small in-process search over the curated guidance library (no network, no tenant data). Deliberately simple keyword scoring so
/// results are explainable. Swap for Azure AI Search later behind the same Search signature.
/// Validated at construction: unique ids, https links on Microsoft domains only.
/// </summary>
public sealed class GuidanceIndex
{
    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "the","and","for","with","how","what","can","you","our","are","that","this","from","into","about","should","would","could","have","need","want",
        "please","help","make","sure","using","use","when","which","who","why","does","not","all","any","has","its","also","more","than","them","they",
    };
    private static readonly Regex Word = new(@"[a-z0-9][a-z0-9\-]*", RegexOptions.Compiled);

    private const int MinScore = 3;

    private readonly IReadOnlyList<(GuidanceEntry E, HashSet<string> Title, HashSet<string> Keys, HashSet<string> Summary, HashSet<string> Product)> _rows;

    public GuidanceIndex(IReadOnlyList<GuidanceEntry> entries, string version = "none")
    {
        Version = version;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (string.IsNullOrWhiteSpace(e.Id) || !seen.Add(e.Id)) throw new InvalidOperationException($"Guidance entry id '{e.Id}' is empty or duplicated.");
            if (!Uri.TryCreate(e.Url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps ||
                !(u.Host.Equals("microsoft.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Guidance entry '{e.Id}' must link to an https microsoft.com page.");
        }
        Entries = entries;
        _rows = entries.Select(e => (e, Tokens(e.Title), Tokens(string.Join(' ', e.Keywords)), Tokens(e.Summary), Tokens(e.Product))).ToList();
    }

    public string Version { get; }
    public IReadOnlyList<GuidanceEntry> Entries { get; }
    public static GuidanceIndex Empty { get; } = new([]);

    public IReadOnlyList<GuidanceEntry> Search(string topic, int max = 3)
    {
        var q = Tokens(topic);
        if (q.Count == 0) return [];
        var lower = topic.ToLowerInvariant();
        return _rows
            .Select(r =>
            {
                var score = 0;
                foreach (var t in q)
                {
                    if (r.Title.Contains(t)) score += 3;
                    if (r.Keys.Contains(t)) score += 3;
                    if (r.Summary.Contains(t)) score += 1;
                    if (r.Product.Contains(t)) score += 2;
                }
                foreach (var k in r.E.Keywords) if (k.Contains(' ') || k.Contains('-')) { if (lower.Contains(k.ToLowerInvariant())) score += 4; }
                return (r.E, score);
            })
            .Where(x => x.score >= MinScore)   // a lone word in a summary is not a match: needs a title, keyword or product hit
            .OrderByDescending(x => x.score).ThenBy(x => x.E.Id, StringComparer.Ordinal)
            .Take(max).Select(x => x.E).ToList();
    }

    private static HashSet<string> Tokens(string s)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Word.Matches(s.ToLowerInvariant()))
        {
            var t = m.Value.Trim('-');
            if (t.Length < 3 || Stop.Contains(t)) continue;
            set.Add(t);
            if (t.Length > 4 && t.EndsWith('s')) set.Add(t[..^1]);   // crude plural folding: accounts -> account
        }
        return set;
    }
}
