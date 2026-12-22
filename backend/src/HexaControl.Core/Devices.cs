using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HexaControl.Core;

// ---- Port (implemented in Connectors with Microsoft Graph, and in Infrastructure with invented data) ----

/// <summary>One managed Windows device. State is Intune's raw complianceState. Names are shown on screen and exported, never sent to the AI or logged.</summary>
public sealed record DeviceRecord(string Name, string PrimaryUser, string State, string OsVersion, DateTimeOffset? LastSync);

public sealed record DeviceSnapshot(
    IReadOnlyList<DeviceRecord> Devices, IReadOnlyList<string> MissingPermissions, IReadOnlyList<string> Limits, bool Truncated, bool Failed);

public interface IDeviceReader
{
    /// <summary>Windows devices managed by Intune. With a group id: only devices of people in that group (nested groups included).</summary>
    Task<DeviceSnapshot> ReadWindowsAsync(string? groupId, CancellationToken ct);
}

// ---- The report ----

public sealed class DeviceService(IDeviceReader reader, IAuditStore audit, AnswerStore store, TimeProvider clock)
{
    public const int StaleDays = 30;
    private static readonly RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex DeviceWord = new(@"\b(devices?|laptops?|computers?|pcs?|machines?|endpoints?)\b", O);
    private static readonly Regex StateWord = new(@"\b(compliant|compliance|non-?compliant|stale|sync(ed|s)?|intune)\b", O);
    private static readonly Regex ReportWord = new(@"\bcompliance\s+report\b|\bwindows\b.*\bcompliance\b", O);
    private static readonly Regex NonCompliantWord = new(@"\b(non-?compliant|not\s+compliant|failing|fail(ed|s)?)\b", O);
    private static readonly Regex StaleWord = new(@"\b(stale|not\s+synced|haven'?t\s+synced|hasn'?t\s+synced|no\s+sync|inactive|not\s+checked\s+in|out\s+of\s+date)\b", O);
    private static readonly Regex ClearWord = new(@"\b(show\s+all|everything|all\s+devices|clear|no\s+filter|remove\s+the\s+filter)\b", O);

    public static bool IsDeviceQuestion(string message) =>
        ReportWord.IsMatch(message) || (DeviceWord.IsMatch(message) && StateWord.IsMatch(message));

    /// <summary>"Show only non-compliant", "just the stale ones", "show all" after a device answer.</summary>
    public static bool IsFilterFollowUp(string message) => NonCompliantWord.IsMatch(message) || StaleWord.IsMatch(message) || ClearWord.IsMatch(message);

    /// <summary>The filter a message asks for ("noncompliant", "stale") or "" for none; null when the message does not say.</summary>
    public static string? FilterIn(string message) =>
        ClearWord.IsMatch(message) ? "" : NonCompliantWord.IsMatch(message) ? "noncompliant" : StaleWord.IsMatch(message) ? "stale" : null;

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..8];

    private static string Category(string state) => state.ToLowerInvariant() switch { "compliant" => "Compliant", "noncompliant" => "Not compliant", _ => "Other" };
    private static string Pretty(string state) => Category(state) == "Other" ? $"Other: {(string.IsNullOrWhiteSpace(state) ? "unknown" : state)}" : Category(state);

    public async Task<AdvisorAnswer> RunAsync(ChatRequest req, string message, string callerOid, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var group = (req.Picked ?? []).FirstOrDefault(p => p.Type == "group");
        if (group is not null && !Guid.TryParse(group.Id, out _)) throw new ArgumentException("The picked group is not valid.");
        var filter = FilterIn(message) ?? req.Context?.Filter ?? "";

        var snap = await reader.ReadWindowsAsync(group?.Id, ct);
        var scope = group is null ? "All Windows devices managed by Intune" : "Windows devices of people in 1 group";
        var evidence = new EvidenceItem("Intune", "Microsoft Intune managed devices (read-only)", now, scope, snap.MissingPermissions, snap.Limits.ToList());
        var key = group?.Id ?? "tenant";

        if (snap.MissingPermissions.Count > 0 && snap.Devices.Count == 0)
        {
            var a = new AdvisorAnswer(RequestTypes.Report, AnswerStatus.Partial,
                $"I could not read the devices. Microsoft refused access: the permission {string.Join(" and ", snap.MissingPermissions)} is missing or not approved.",
                Confidence.Unknown, [evidence], [],
                ["This is not the same as \"there are no devices\": nothing could be read. An administrator needs to grant the permission and approve it."], [], new AnswerContext(Topic: "devices"));
            Record(callerOid, key, 0, a.Status, now);
            return a;
        }
        if (snap.Failed)
        {
            var a = new AdvisorAnswer(RequestTypes.Report, AnswerStatus.Error, "I could not read the devices right now. Please try again.", Confidence.Unknown, [evidence], [], [], [], new AnswerContext(Topic: "devices"));
            Record(callerOid, key, 0, a.Status, now);
            return a;
        }

        var devices = snap.Devices;
        var cutoff = now.AddDays(-StaleDays);
        bool IsStale(DeviceRecord d) => d.LastSync is null || d.LastSync < cutoff;
        int compliant = devices.Count(d => Category(d.State) == "Compliant");
        int nonCompliant = devices.Count(d => Category(d.State) == "Not compliant");
        int other = devices.Count(d => Category(d.State) == "Other");
        int stale = devices.Count(IsStale);
        // The three groups must add up to the total. If they ever do not, say so instead of showing wrong numbers.
        if (compliant + nonCompliant + other != devices.Count) throw new InvalidOperationException("Device counts do not add up.");

        var shown = devices.Where(d => filter switch { "noncompliant" => Category(d.State) == "Not compliant", "stale" => IsStale(d), _ => true })
            .OrderBy(d => Category(d.State) == "Not compliant" ? 0 : IsStale(d) ? 1 : Category(d.State) == "Other" ? 2 : 3)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var columns = new[] { "Device", "Primary user", "Compliance", "OS version", "Last sync (UTC)", "Days since sync" };
        var all = shown.Select(d => (IReadOnlyList<string>)
        [
            d.Name, d.PrimaryUser, Pretty(d.State), d.OsVersion,
            d.LastSync is { } s ? s.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "Never",
            d.LastSync is { } l ? Math.Max(0, (int)(now - l).TotalDays).ToString(CultureInfo.InvariantCulture) : "",
        ]).ToList();
        var exportId = store.Put(callerOid, new StoredTable("Windows compliance", columns, all, now));

        string I(int n) => n.ToString(CultureInfo.InvariantCulture);
        var filterText = filter switch { "noncompliant" => "not compliant", "stale" => $"with no sync for over {StaleDays} days", _ => "" };
        var headline = devices.Count == 0
            ? "No Windows devices were found for this scope."
            : $"{devices.Count} Windows device{(devices.Count == 1 ? "" : "s")}: {compliant} compliant, {nonCompliant} not compliant, {other} in other states. {stale} {(stale == 1 ? "has" : "have")} not synced in over {StaleDays} days.";
        if (filter != "" && devices.Count > 0) headline += $" Showing only the {all.Count} {filterText}.";

        var blocks = new List<AnswerBlock>
        {
            new("Metrics", "Summary", Metrics:
            [
                new MetricItem("Devices", I(devices.Count)), new MetricItem("Compliant", I(compliant)),
                new MetricItem("Not compliant", I(nonCompliant)), new MetricItem("Other or unknown", I(other)),
                new MetricItem($"No sync for {StaleDays}+ days", I(stale)),
            ]),
        };
        var rawOther = devices.Where(d => Category(d.State) == "Other").GroupBy(d => string.IsNullOrWhiteSpace(d.State) ? "unknown" : d.State, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Select(g => (IReadOnlyList<string>)[g.Key, I(g.Count())]).ToList();
        if (rawOther.Count > 0) blocks.Add(new("Table", "Other states (as Intune reports them)", Table: new TableData(["State", "Devices"], rawOther, rawOther.Count)));
        if (all.Count > 0)
            blocks.Add(new("Table", filter == "" ? "Devices (not compliant first)" : $"Devices {filterText}", Table: new TableData(columns, all.Take(LicenceService.PageSize).ToList(), all.Count, Pageable: true)));

        var unknowns = new List<string>
        {
            "Compliance is Intune's own verdict at each device's last check-in. A device that has not synced recently may have changed since.",
            "Devices with no assigned user have an empty primary user. A device that has never synced is counted as having no sync for over 30 days.",
        };
        if (snap.Truncated) unknowns.Add($"Only the first {devices.Count} devices were read. Larger fleets are not read in full.");
        if (group is not null) unknowns.Add("Devices are matched to the group through their primary user. Shared or user-less devices are not included.");

        var actions = new List<NextAction> { new("Download CSV", "export", exportId) };
        if (filter != "noncompliant" && nonCompliant > 0) actions.Add(new NextAction("Show only not compliant", "ask", "Show only non-compliant devices"));
        if (filter != "stale" && stale > 0) actions.Add(new NextAction($"Show only no sync for {StaleDays}+ days", "ask", "Show only stale devices"));
        if (filter != "") actions.Add(new NextAction("Show all devices", "ask", "Show all devices"));

        var answer = new AdvisorAnswer(RequestTypes.Report, AnswerStatus.Answered, headline, Confidence.Confirmed, [evidence], blocks, unknowns, actions,
            new AnswerContext(Topic: "devices", Filter: filter), null, exportId);
        Record(callerOid, key, all.Count, answer.Status, now);
        return answer;
    }

    private void Record(string oid, string target, int rows, string outcome, DateTimeOffset now) =>
        audit.Append(new AuditEvent(Guid.NewGuid().ToString(), now, oid, "", $"devices:{Hash(target)}", "lookup", $"rows={rows}", outcome));
}
