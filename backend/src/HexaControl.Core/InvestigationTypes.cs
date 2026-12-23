using System.Text.RegularExpressions;

namespace HexaControl.Core;

// ENG-002 sign-in investigation (Phase 1). Read-only. No AI is used anywhere in this feature.

public sealed class InvestigationOptions
{
    /// <summary>Feature flag Investigations:SignIn:Enabled. Off by default.</summary>
    public bool Enabled { get; set; }
    /// <summary>R4: people whose sign-ins may be searched are the members of these groups. Empty list means nobody unless AllUsers is true.</summary>
    public string[] AllowedGroupIds { get; set; } = [];
    public bool AllUsers { get; set; }
    /// <summary>Alias key (what a person picks or types) to the text matched inside the app name Microsoft reports. Filtering happens in code, never in OData.</summary>
    public Dictionary<string, string[]> AppAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase) { ["teams"] = ["Teams"] };
    public int HalfWindowMinutes { get; set; } = 30;
    public int MaxWindowDays { get; set; } = 7;
    public int MaxEvents { get; set; } = 200;
    public int CaseMinutes { get; set; } = 60;
    public int MaxCasesPerUser { get; set; } = 10;
    /// <summary>Sign-in log retention to assume (about 30 days with Entra ID P1 or P2; confirm in the tenant).</summary>
    public int RetentionDays { get; set; } = 30;
    /// <summary>The tenant the app serves. A caller token from another tenant is refused.</summary>
    public string? TenantId { get; set; }
    /// <summary>True when real Entra tokens are used: a missing tenant claim is then refused. Dev tokens have none.</summary>
    public bool RequireTenantClaim { get; set; }
    /// <summary>Phase 3: look the sign-in's device up in Intune. Off by default: it needs DeviceManagementManagedDevices.Read.All, which is a separate approval.</summary>
    public bool DeviceCorrelation { get; set; }
}

/// <summary>The states that must never be merged (spec section 5). A case carries exactly one.</summary>
public static class EvidenceStates
{
    public const string Ok = "ok", NoEvents = "no-events", NoPermission = "no-permission", NoLicence = "no-licence",
        OutsideRetention = "outside-retention", Throttled = "throttled", ConnectorOff = "connector-off", Error = "error";
}

public static class EvidenceStatus { public const string Complete = "COMPLETE", Partial = "PARTIAL", Unavailable = "UNAVAILABLE"; }

public enum SourceState { Ok, NoPermission, NoLicence, Throttled, ConnectorOff, Failed }

public sealed record UserCandidate(string Id, string DisplayName, string UserPrincipalName, bool Enabled);
public sealed record UserSearch(IReadOnlyList<UserCandidate> Users, SourceState State, IReadOnlyList<string> MissingPermissions);
public sealed record UserFetch(UserCandidate? User, SourceState State, IReadOnlyList<string> MissingPermissions);
public sealed record GroupFetch(IReadOnlyCollection<string> GroupIds, SourceState State, IReadOnlyList<string> MissingPermissions);

public sealed record CaPolicyResult(string Name, string Result, IReadOnlyList<string> GrantControls, IReadOnlyList<string> SessionControls)
{
    /// <summary>Report-only results never explain a block. They are listed apart.</summary>
    public bool IsReportOnly => Result.StartsWith("reportOnly", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// One sign-in as the case shows it (spec section 7). Text fields come from Microsoft's record and from tenant names: untrusted, shown as text only.
/// CaPolicies is null when Microsoft did not return the list (unavailable), which is different from an empty list (none applied).
/// </summary>
public sealed record SignInCaseEvent(
    string Id, DateTimeOffset TimeUtc, string App, string? Client, string? CorrelationId, string RequestId,
    string Outcome, int ErrorCode, string? FailureReason, string? AdditionalDetails,
    string? CaStatus, IReadOnlyList<CaPolicyResult>? CaPolicies,
    string? Ip, string? Location, string? DeviceId, string? DeviceName, string? Requirement);

public sealed record SignInRead(IReadOnlyList<SignInCaseEvent> Events, SourceState State, bool Truncated, IReadOnlyList<string> MissingPermissions, IReadOnlyList<string> Limits);

/// <summary>Port to Microsoft Graph (real, GET only) or to invented fixtures (tests and demo mode).</summary>
public interface ISignInEvidenceSource
{
    /// <summary>At most 10 users. The query has been validated by <see cref="LookupQuery"/> first.</summary>
    Task<UserSearch> SearchUsersAsync(string query, CancellationToken ct);
    Task<UserFetch> GetUserAsync(string userId, CancellationToken ct);
    Task<GroupFetch> GroupIdsOfAsync(string userId, CancellationToken ct);
    Task<SignInRead> ReadSignInsAsync(string userId, DateTimeOffset from, DateTimeOffset to, int maxEvents, CancellationToken ct);
}

public sealed record WindowUtc(DateTimeOffset From, DateTimeOffset To);
public sealed record CaseFinding(string Type, string Certainty, int Rank, IReadOnlyList<string> EvidenceIds, string Summary);
public sealed record RecommendedCheck(string Text, string? PortalUrl, string Validate);

/// <summary>The case contract from the spec. Findings and checks stay empty until the diagnosis rules arrive (Phase 2).</summary>
public sealed record SignInCase(
    string CaseId, string TenantId, string SubjectUserId, string SubjectDisplayName, WindowUtc WindowUtc, string TimeZone, string? AppFilter,
    IReadOnlyList<SignInCaseEvent> Events, IReadOnlyList<string> SelectedSignInIds, string EvidenceStatus, string State,
    IReadOnlyList<CaseFinding> Findings, IReadOnlyList<RecommendedCheck> RecommendedChecks,
    IReadOnlyList<string> Limitations, IReadOnlyList<string> MissingPermissions, DateTimeOffset CollectedAt, string ChangeStatus,
    string InterpretedScope, bool Truncated);

public sealed record EventView(SignInCaseEvent Event, IReadOnlyList<CaPolicyResult>? Applied, IReadOnlyList<CaPolicyResult>? ReportOnly, bool CaDetailsAvailable, IReadOnlyList<string> Notes);

public sealed record UserLookupResponse(IReadOnlyList<UserCandidate> Users, string State, IReadOnlyList<string> MissingPermissions, IReadOnlyList<string> Notes);

public sealed record SignInLookupRequest(string? Query);
public sealed record SignInSearchRequest(string? SubjectUserId, string? Date, string? EndDate, string? Time, int? HalfWindowMinutes, string? TimeZone, string? App, string? CorrelationId);

/// <summary>Out-of-scope and unknown subjects both raise this. The response never says which, and carries no user detail.</summary>
public sealed class SubjectDeniedException() : Exception("You cannot investigate this person.");
public sealed class CaseNotFoundException() : Exception("Case not found.");

/// <summary>Error-code categories that the spec table (section 6) defines as "Interrupted". The full playbook file replaces this in Phase 2.</summary>
public static class SignInOutcome
{
    private static readonly HashSet<int> Interrupted = [50058, 50140, 50072, 50079, 50076];
    public static string For(int errorCode) => errorCode == 0 ? "success" : Interrupted.Contains(errorCode) ? "interrupted" : "failure";
}

public sealed record Caller(string Oid, string? TenantId, bool IsConsultant, bool IsProductAdmin)
{
    public bool MayInvestigate => IsConsultant || IsProductAdmin;
}

public static class InvestigationInput
{
    private static readonly Regex AppText = new(@"^[\p{L}\p{N} ._-]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex Id = new(@"^[A-Za-z0-9-]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex CaseIdText = new("^[0-9a-f]{24}$", RegexOptions.Compiled);

    public static bool IsAppText(string? s) => s is not null && AppText.IsMatch(s);
    public static bool IsEventId(string? s) => s is not null && Id.IsMatch(s);
    public static bool IsCaseId(string? s) => s is not null && CaseIdText.IsMatch(s);

    public static string Clip(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];
}
