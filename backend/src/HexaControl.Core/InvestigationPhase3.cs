using System.Globalization;

namespace HexaControl.Core;

// ENG-002 Phase 3 (only when asked): follow-ups, Intune device correlation, change draft. Deterministic: no AI, no tenant writes.

// ---- Intune device correlation (spec R2: the sign-in carries the Entra device id; Intune is queried by azureADDeviceId) ----

public sealed record DeviceInfo(string Compliance, string? OperatingSystem, string? OsVersion, DateTimeOffset? LastSync);
public sealed record DeviceFetch(SourceState State, DeviceInfo? Device, bool Ambiguous, IReadOnlyList<string> MissingPermissions);

public interface IDeviceEvidenceSource
{
    /// <summary>Looks a device up by its Entra device id. Returns what Intune says about it, or why it cannot.</summary>
    Task<DeviceFetch> FindByEntraDeviceIdAsync(string entraDeviceId, CancellationToken ct);
}

public static class DeviceStates
{
    public const string Ok = "ok", NotFound = "not-found", NoDevice = "no-device", Ambiguous = "ambiguous";
}

/// <summary>What Intune says about the device used in one sign-in. State is never merged: unknown is not "fine".</summary>
public sealed record DeviceEvidence(string SignInId, string State, string Certainty, string Summary, DeviceInfo? Device,
    IReadOnlyList<string> MissingPermissions, IReadOnlyList<string> Notes);

// ---- Follow-ups: fixed questions about a case that is already loaded. No free text, no new tenant read. ----

public sealed record FollowUpRequest(string? Key, string? SignInId);
public sealed record FollowUpAnswer(string Key, string Title, string Answer, IReadOnlyList<string> EvidenceIds, IReadOnlyList<string> Limitations);

public static class SignInFollowUps
{
    public static readonly IReadOnlyList<(string Key, string Title)> Keys =
    [
        ("next", "What happened next?"),
        ("same-error", "Did the same error happen again?"),
        ("other-apps", "Were other apps affected?"),
        ("policies", "Which policies were involved?"),
    ];

    public static FollowUpAnswer Answer(SignInCase c, string key, SignInCaseEvent? sel)
    {
        var tz = TimeRange.TimeZoneFor(c.TimeZone);
        string T(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, tz).ToString("HH:mm", CultureInfo.InvariantCulture) + " " + c.TimeZone;
        string Say(SignInCaseEvent e) => $"{T(e.TimeUtc)} {Show(e.App)}: {Word(e)}";
        var title = Keys.First(k => k.Key == key).Title;
        var limits = new List<string> { "Based only on the sign-ins already read for this case. Nothing new was read from the tenant." };
        if (c.AppFilter is not null) limits.Add($"This search was limited to {c.AppFilter}, so sign-ins to other apps were not read.");
        if (c.Truncated) limits.Add("The list was cut off at the maximum, so later sign-ins may be missing.");
        limits.Add("Only interactive sign-ins are included.");
        FollowUpAnswer Done(string text, IEnumerable<string> ids) => new(key, title, text, ids.ToList(), limits);

        if (c.State != EvidenceStates.Ok || c.Events.Count == 0)
            return Done("There are no sign-ins in this case to look through. That does not show that nothing happened.", []);

        var ordered = c.Events.OrderBy(e => e.TimeUtc).ToList();
        switch (key)
        {
            case "next":
            {
                if (sel is null) throw new ArgumentException("Choose a sign-in first.");
                var later = ordered.Where(e => e.TimeUtc > sel.TimeUtc && e.Id != sel.Id).Take(5).ToList();
                return later.Count == 0
                    ? Done($"No later sign-in was found in this search, which ends at {T(c.WindowUtc.To)}. That does not show that none happened afterwards.", [sel.Id])
                    : Done("After this sign-in: " + string.Join("; ", later.Select(Say)) + ".", later.Select(e => e.Id).Prepend(sel.Id));
            }
            case "same-error":
            {
                if (sel is null) throw new ArgumentException("Choose a sign-in first.");
                if (sel.ErrorCode == 0) return Done("This sign-in succeeded, so there is no error to compare.", [sel.Id]);
                var same = ordered.Where(e => e.ErrorCode == sel.ErrorCode).ToList();
                return same.Count == 1
                    ? Done($"Error {sel.ErrorCode} appears once in this search.", [sel.Id])
                    : Done($"Error {sel.ErrorCode} appears {same.Count} times in this search: " + string.Join("; ", same.Select(e => T(e.TimeUtc) + " " + Show(e.App))) + ".", same.Select(e => e.Id));
            }
            case "other-apps":
            {
                var groups = ordered.GroupBy(e => Show(e.App)).ToList();
                var parts = groups.Select(g => $"{g.Key}: {g.Count(e => e.Outcome == "success")} succeeded, {g.Count(e => e.Outcome == "failure")} failed, {g.Count(e => e.Outcome == "interrupted")} asked for more proof");
                return Done($"{groups.Count} app{(groups.Count == 1 ? "" : "s")} in this search. " + string.Join("; ", parts) + ".", ordered.Select(e => e.Id));
            }
            default: // policies
            {
                var withCa = ordered.Where(e => e.CaPolicies is not null).ToList();
                var missing = ordered.Count - withCa.Count;
                var lines = withCa.SelectMany(e => e.CaPolicies!).GroupBy(p => (p.Name, p.Result)).OrderBy(g => g.Key.Name)
                    .Select(g => $"\"{g.Key.Name}\" ({g.Key.Result}) in {g.Count()} sign-in{(g.Count() == 1 ? "" : "s")}").ToList();
                var text = lines.Count == 0 ? "No Conditional Access policy was listed for these sign-ins." : "Listed by Microsoft: " + string.Join("; ", lines) + ". Report-only results never explain a block.";
                if (missing > 0) text += $" Microsoft returned no policy details for {missing} of {ordered.Count} sign-ins, so none is named for them.";
                return Done(text, ordered.Select(e => e.Id));
            }
        }
    }

    private static string Show(string app) => string.IsNullOrWhiteSpace(app) ? "an unknown app" : app;
    private static string Word(SignInCaseEvent e) => e.Outcome switch
    {
        "success" => "succeeded",
        "interrupted" => $"asked for more proof (error {e.ErrorCode})",
        _ => $"failed (error {e.ErrorCode})",
    };
}

// ---- Change draft: a recommendation for an approver to read. It names no person and is never applied. ----

public static class SignInChangeDraft
{
    public const string ScenarioId = "signin-recommendation";

    public static ChangePackage Build(SignInCase c, string playbookVersion)
    {
        if (c.Findings.Count == 0) throw new ArgumentException("Analyse the sign-in first, then create a draft.");
        string Clean(string s) => string.IsNullOrEmpty(c.SubjectDisplayName) ? s : s.Replace(c.SubjectDisplayName, "the person", StringComparison.OrdinalIgnoreCase);
        var top = c.Findings.OrderBy(f => f.Rank).First();
        var evidence = new List<string>
        {
            $"Sign-in case {c.CaseId[..8]}, {c.Events.Count} sign-in{(c.Events.Count == 1 ? "" : "s")} read at {c.CollectedAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC",
            $"Certainty of the main finding: {top.Certainty}",
        };
        evidence.AddRange(c.Limitations.Take(3).Select(Clean));
        return new ChangePackage(
            ScenarioId, $"Sign-in follow-up: {Clean(top.Type)}", "signin-case", "One sign-in case. No person is named.", "recommendation", "Recommendation only",
            c.Findings.OrderBy(f => f.Rank).Select(f => Clean($"{f.Certainty}: {f.Summary}")).ToList(),
            [new RolloutStage("Review", "An approver reads the findings and the checks below. Nothing is applied by this request.")],
            c.RecommendedChecks.Select(k => Clean(k.Validate)).Distinct().ToList(),
            c.RecommendedChecks.Select(k => "Check: " + Clean(k.Text)).ToList(),
            [], evidence, "Nothing was changed, so there is nothing to roll back.", playbookVersion, DraftPendingSme: true);
    }
}
