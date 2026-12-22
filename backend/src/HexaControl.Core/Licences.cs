using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HexaControl.Core;

// ---- Port (implemented in Connectors with Microsoft Graph, and in Infrastructure with invented data) ----

public sealed record SkuInfo(string SkuId, string PartNumber, IReadOnlyDictionary<string, string> Plans);
public sealed record AssignedSku(string SkuId, IReadOnlyList<string> DisabledPlans);
/// <summary>One person's licence state. Name and sign-in name are shown on screen and exported, never sent to the AI or logged.</summary>
public sealed record LicenceMember(string Name, string SignInName, bool AccountEnabled, IReadOnlyList<AssignedSku> Licences);

public sealed record LicenceSnapshot(
    IReadOnlyList<LicenceMember> Members, IReadOnlyList<SkuInfo> Skus, IReadOnlyList<string> MissingPermissions,
    IReadOnlyList<string> Limits, bool Truncated, bool Failed);

public interface ILicenceReader
{
    /// <summary>Members of a group, including nested groups. Capped; Truncated says when the cap was hit.</summary>
    Task<LicenceSnapshot> ReadGroupAsync(string groupId, CancellationToken ct);
    Task<LicenceSnapshot> ReadUserAsync(string userId, CancellationToken ct);
}

// ---- Friendly names. Unknown codes are shown as they are, never guessed. ----

public static class SkuNames
{
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SPE_E3"] = "Microsoft 365 E3", ["SPE_E5"] = "Microsoft 365 E5", ["SPE_F1"] = "Microsoft 365 F3",
        ["ENTERPRISEPACK"] = "Office 365 E3", ["ENTERPRISEPREMIUM"] = "Office 365 E5",
        ["SPB"] = "Microsoft 365 Business Premium", ["O365_BUSINESS_PREMIUM"] = "Microsoft 365 Business Standard", ["O365_BUSINESS_ESSENTIALS"] = "Microsoft 365 Business Basic",
        ["EMS"] = "Enterprise Mobility + Security E3", ["EMSPREMIUM"] = "Enterprise Mobility + Security E5",
        ["AAD_PREMIUM"] = "Entra ID P1", ["AAD_PREMIUM_P2"] = "Entra ID P2",
    };
    public static string Label(string partNumber) => Known.TryGetValue(partNumber, out var n) ? $"{n} ({partNumber})" : partNumber;
}

/// <summary>"Missing the required licence" needs a rule. The rule comes from the person asking; E5 is never assumed.</summary>
public static class RequiredLicence
{
    private static readonly Regex Family = new(@"\b(E[135]|F[135]|P[12])\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex RuleWords = new(@"\b(missing|without|lack(ing)?|not have|don'?t have|should have|must have|requir(e|ed|es)|exceptions?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool AsksForRule(string message) => RuleWords.IsMatch(message);

    /// <summary>The family the person named (E5, E3, P2, ...), or null.</summary>
    public static string? Named(string message) => Family.Match(message) is { Success: true } m ? m.Value.ToUpperInvariant() : null;

    /// <summary>E5 for SPE_E5, P2 for AAD_PREMIUM_P2; null when the code has no such family.</summary>
    public static string? FamilyOf(string partNumber) =>
        Regex.Match(partNumber, @"(?:^|_)(E[135]|F[135]|P[12])(?:$|_)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) is { Success: true } m ? m.Groups[1].Value.ToUpperInvariant() : null;

    public static bool Matches(string family, string partNumber) =>
        Regex.IsMatch(SkuNames.Label(partNumber), $@"(^|[\s_(]){Regex.Escape(family)}($|[\s_)])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

// ---- Short-lived, per-user copy of a table so it can be paged and exported. Memory only: no export files are stored. ----

public sealed record StoredTable(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, DateTimeOffset Expires);

public sealed class AnswerStore(TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private const int MaxPerUser = 5;
    private readonly ConcurrentDictionary<string, (string Owner, StoredTable Table)> _items = new();

    public string Put(string ownerOid, StoredTable table)
    {
        Sweep();
        var mine = _items.Where(kv => kv.Value.Owner == ownerOid).OrderBy(kv => kv.Value.Table.Expires).ToList();
        foreach (var old in mine.Take(Math.Max(0, mine.Count - (MaxPerUser - 1)))) _items.TryRemove(old.Key, out _);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        _items[id] = (ownerOid, table with { Expires = clock.GetUtcNow() + Lifetime });
        return id;
    }

    /// <summary>Only the caller's own, unexpired table. Anything else looks the same as "not found".</summary>
    public StoredTable? Get(string ownerOid, string id)
    {
        Sweep();
        return _items.TryGetValue(id, out var v) && v.Owner == ownerOid ? v.Table : null;
    }

    private void Sweep()
    {
        var now = clock.GetUtcNow();
        foreach (var kv in _items.Where(kv => kv.Value.Table.Expires <= now).ToList()) _items.TryRemove(kv.Key, out _);
    }
}

// ---- The lookup ----

public sealed class LicenceService(ILicenceReader reader, IAuditStore audit, AnswerStore store, TimeProvider clock)
{
    public const int PageSize = 50;
    private static readonly Regex Words = new(@"\blicen[cs]es?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..8];

    public static bool IsLicenceQuestion(string message, string? previousType, bool hasPicked) =>
        Words.IsMatch(message)
        || (RequiredLicence.AsksForRule(message) && RequiredLicence.Named(message) is not null && hasPicked)
        || (hasPicked && previousType is RequestTypes.TenantQuery or RequestTypes.Report && (RequiredLicence.AsksForRule(message) || RequiredLicence.Named(message) is not null));

    private static AdvisorAnswer Ask(string headline, string why, IEnumerable<NextAction>? choices = null) =>
        new(RequestTypes.TenantQuery, AnswerStatus.NeedsClarification, headline, Confidence.Unknown, [], [], [why], (choices ?? []).ToList(), new AnswerContext());

    public async Task<AdvisorAnswer> RunAsync(ChatRequest req, string message, string callerOid, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var group = (req.Picked ?? []).FirstOrDefault(p => p.Type == "group");
        var user = (req.Picked ?? []).FirstOrDefault(p => p.Type == "user");
        var target = group ?? user;
        if (target is null)
            return Ask("Which group or person is this about? Type @ and choose one from the list.",
                "Names typed as plain text are not used, because they cannot be matched to the right group or account or kept out of the AI service reliably.");
        if (!Guid.TryParse(target.Id, out var gid)) throw new ArgumentException("The picked item is not valid.");

        var snap = group is not null ? await reader.ReadGroupAsync(gid.ToString(), ct) : await reader.ReadUserAsync(gid.ToString(), ct);
        var scope = group is not null ? "1 group, including nested groups" : "1 person";
        var evidence = new EvidenceItem("Entra", "Microsoft Graph users and subscribed licences (read-only)", now, scope, snap.MissingPermissions, snap.Limits.ToList());

        if (snap.MissingPermissions.Count > 0 && snap.Members.Count == 0)
        {
            var a = new AdvisorAnswer(RequestTypes.TenantQuery, AnswerStatus.Partial,
                $"I could not read the licences. Microsoft refused access: the permission {string.Join(" and ", snap.MissingPermissions)} is missing or not approved.",
                Confidence.Unknown, [evidence], [],
                ["This is not the same as \"nobody has a licence\": nothing could be read. An administrator needs to grant the permission and approve it."], [], new AnswerContext());
            Record(callerOid, gid, 0, a.Status, now);
            return a;
        }
        if (snap.Failed)
        {
            var a = new AdvisorAnswer(RequestTypes.TenantQuery, AnswerStatus.Error, "I could not read the licences right now. Please try again.", Confidence.Unknown, [evidence], [], [], [], new AnswerContext());
            Record(callerOid, gid, 0, a.Status, now);
            return a;
        }

        // SKU names. When the licence list could not be read, names fall back to a short id and the answer says so.
        var skuById = snap.Skus.ToDictionary(s => s.SkuId, StringComparer.OrdinalIgnoreCase);
        string SkuLabel(string id) => skuById.TryGetValue(id, out var s) ? SkuNames.Label(s.PartNumber) : $"Unknown licence ({id[..Math.Min(8, id.Length)]})";
        string PlanLabel(string skuId, string planId) =>
            skuById.TryGetValue(skuId, out var s) && s.Plans.TryGetValue(planId, out var n) ? n : $"plan {planId[..Math.Min(8, planId.Length)]}";

        // The rule for "missing the required licence" comes from the person. Never assumed.
        var family = RequiredLicence.Named(message) ?? ((req.Context?.Rule is { Length: > 0 } carried && RequiredLicence.AsksForRule(message)) ? carried : null);
        var needsRule = family is null && RequiredLicence.AsksForRule(message) && group is not null
                        && !Regex.IsMatch(message, @"\bexceptions?\b", RegexOptions.IgnoreCase);
        if (needsRule)
        {
            var top = snap.Members.SelectMany(m => m.Licences).GroupBy(l => l.SkuId).OrderByDescending(g => g.Count()).Take(3)
                .Select(g => skuById.TryGetValue(g.Key, out var s) ? s.PartNumber : null).Where(p => p is not null && RequiredLicence.FamilyOf(p) is not null).ToList();
            return Ask("Which licence should everyone in this group have?", "\"Missing the required licence\" needs a rule, and I will not assume one.",
                top.Select(p => new NextAction(SkuNames.Label(p!), "ask", $"Who is missing {RequiredLicence.FamilyOf(p!)}?")));
        }

        var rows = new List<(string[] Cells, bool Exception)>();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var planCounts = new Dictionary<(string, string), int>();
        int unlicensed = 0, disabledWithLicence = 0, wrongLicence = 0;
        foreach (var m in snap.Members.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            var notes = new List<string>();
            if (m.Licences.Count == 0) { unlicensed++; notes.Add("No licence"); }
            if (!m.AccountEnabled && m.Licences.Count > 0) { disabledWithLicence++; notes.Add("Account is disabled but still holds a licence"); }
            if (family is not null && m.Licences.Count > 0
                && !m.Licences.Any(l => skuById.TryGetValue(l.SkuId, out var s) && RequiredLicence.Matches(family, s.PartNumber)))
            { wrongLicence++; notes.Add($"Has a licence but not {family}"); }
            var off = new List<string>();
            foreach (var l in m.Licences)
            {
                counts[l.SkuId] = counts.GetValueOrDefault(l.SkuId) + 1;
                foreach (var p in l.DisabledPlans) { planCounts[(l.SkuId, p)] = planCounts.GetValueOrDefault((l.SkuId, p)) + 1; off.Add(PlanLabel(l.SkuId, p)); }
            }
            rows.Add(([m.Name, m.SignInName, m.AccountEnabled ? "Enabled" : "Disabled",
                m.Licences.Count == 0 ? "None" : string.Join("; ", m.Licences.Select(l => SkuLabel(l.SkuId))),
                off.Count == 0 ? "" : string.Join("; ", off), string.Join("; ", notes)], notes.Count > 0));
        }
        var ordered = rows.OrderByDescending(r => r.Exception).ThenBy(r => r.Cells[0], StringComparer.OrdinalIgnoreCase).Select(r => (IReadOnlyList<string>)r.Cells).ToList();
        var columns = new[] { "Name", "Sign-in name", "Account", "Licences", "Turned-off parts", "Note" };
        var total = ordered.Count;
        var exportId = store.Put(callerOid, new StoredTable("Licences", columns, ordered, now));

        var licensed = total - unlicensed;
        var exceptions = rows.Count(r => r.Exception);
        string headline;
        if (total == 0) headline = "No people were found in this group.";
        else if (group is null)
            headline = unlicensed == 1 ? "This person has no licence assigned."
                : $"This person holds {snap.Members[0].Licences.Count} licence{(snap.Members[0].Licences.Count == 1 ? "" : "s")}: {string.Join(", ", snap.Members[0].Licences.Select(l => SkuLabel(l.SkuId)))}.";
        else headline = $"{licensed} of {total} {(total == 1 ? "person" : "people")} in this group {(licensed == 1 ? "has" : "have")} a licence. {exceptions} {(exceptions == 1 ? "needs" : "need")} a look.";

        var blocks = new List<AnswerBlock>
        {
            new("Metrics", "Summary", Metrics:
            [
                new MetricItem("People", total.ToString(CultureInfo.InvariantCulture)),
                new MetricItem("Licensed", licensed.ToString(CultureInfo.InvariantCulture)),
                new MetricItem("No licence", unlicensed.ToString(CultureInfo.InvariantCulture)),
                new MetricItem("Disabled with licence", disabledWithLicence.ToString(CultureInfo.InvariantCulture)),
                ..(family is null ? Array.Empty<MetricItem>() : [new MetricItem($"Licensed but not {family}", wrongLicence.ToString(CultureInfo.InvariantCulture))]),
            ]),
        };
        if (counts.Count > 0)
            blocks.Add(new("Table", "Licences in use", Table: new TableData(["Licence", "People"],
                counts.OrderByDescending(c => c.Value).Select(c => (IReadOnlyList<string>)[SkuLabel(c.Key), c.Value.ToString(CultureInfo.InvariantCulture)]).ToList(), counts.Count)));
        if (planCounts.Count > 0)
            blocks.Add(new("Table", "Parts of a licence that are turned off", Table: new TableData(["Licence", "Part turned off", "People"],
                planCounts.OrderByDescending(c => c.Value).Take(20).Select(c => (IReadOnlyList<string>)[SkuLabel(c.Key.Item1), PlanLabel(c.Key.Item1, c.Key.Item2), c.Value.ToString(CultureInfo.InvariantCulture)]).ToList(), planCounts.Count)));
        if (total > 0)
            blocks.Add(new("Table", "People (exceptions first)", Table: new TableData(columns, ordered.Take(PageSize).ToList(), total, Pageable: true)));

        var unknowns = new List<string>();
        if (snap.Truncated) unknowns.Add($"Only the first {total} people were read. Larger groups are not read in full.");
        if (snap.MissingPermissions.Count > 0)
            unknowns.Add($"Licence names could not be read (missing permission {string.Join(", ", snap.MissingPermissions)}), so licences show as short ids. Counts are still correct.");
        if (family is null) unknowns.Add("No rule was given for a required licence, so \"missing licence\" only means no licence at all. Ask \"who is missing E5?\" to check a specific one.");
        if (group is not null) unknowns.Add("Licences assigned through a group are counted as the person's licences. Whether each one is assigned directly or through a group was not checked.");

        var actions = new List<NextAction> { new("Download CSV", "export", exportId) };
        var answer = new AdvisorAnswer(RequestTypes.TenantQuery, AnswerStatus.Answered, headline, Confidence.Confirmed, [evidence], blocks, unknowns, actions,
            new AnswerContext(Rule: family), null, exportId);
        Record(callerOid, gid, total, answer.Status, now);
        return answer;
    }

    private void Record(string oid, Guid target, int rows, string outcome, DateTimeOffset now) =>
        audit.Append(new AuditEvent(Guid.NewGuid().ToString(), now, oid, "", $"lookup:{Hash(target.ToString())}", "lookup", $"rows={rows}", outcome));
}
