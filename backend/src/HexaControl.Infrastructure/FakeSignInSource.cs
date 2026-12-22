using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>
/// Fixture source for ENG-002: invented people at example.com and invented sign-ins, so the screen and the tests need no tenant.
/// It stands in for Microsoft Graph and obeys the same rules (scope is by group, users can be unknown, results can be partial).
/// </summary>
public sealed class FakeSignInSource(IReadOnlyList<FakeSignInSource.Person> people) : ISignInEvidenceSource
{
    public sealed record Person(UserCandidate User, string[] GroupIds, IReadOnlyList<SignInCaseEvent> Events, bool HideCaPolicies = false, int? ThrottleAfter = null);

    // Fixed ids so tests can name people.
    public static readonly string AllowedGroup = "7e57ed00-0000-4000-8000-000000000001";
    public static readonly string OtherGroup = "7e57ed00-0000-4000-8000-000000000002";
    public static readonly string Alex = "a1e4c000-0000-4000-8000-000000000001";
    public static readonly string Priya = "a1e4c000-0000-4000-8000-000000000002";
    public static readonly string Sam = "a1e4c000-0000-4000-8000-000000000003";
    public static readonly string Jordan = "a1e4c000-0000-4000-8000-000000000004";
    public static readonly string Morgan = "a1e4c000-0000-4000-8000-000000000005";   // exists, but not in the allowed group
    public static readonly string Casey = "a1e4c000-0000-4000-8000-000000000006";     // Conditional Access details not returned
    public static readonly string Riley = "a1e4c000-0000-4000-8000-000000000007";     // throttled part-way
    public static readonly string Alexis = "a1e4c000-0000-4000-8000-000000000008";    // second match for "alex"
    public static readonly string Unknown = "a1e4c000-0000-4000-8000-0000000000ff";   // not in the tenant

    /// <summary>When set, every sign-in read returns this state with no events (for no-permission, no-licence and connector-off cases).</summary>
    public SourceState? ForceState { get; set; }
    public int SignInReads { get; private set; }
    public int UserReads { get; private set; }
    public int Calls => SignInReads + UserReads;

    /// <summary>Events are placed on the calendar day before <paramref name="now"/> (UTC), so "yesterday around 10:30" works in demo mode.</summary>
    public static FakeSignInSource Standard(DateTimeOffset now)
    {
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-1);
        DateTimeOffset At(int h, int m) => day.AddHours(h).AddMinutes(m);
        UserCandidate U(string id, string name, string upn, bool on = true) => new(id, name, upn, on);
        string[] In = [AllowedGroup];

        SignInCaseEvent Ev(string id, DateTimeOffset t, string app, int code, string? reason, string? caStatus, IReadOnlyList<CaPolicyResult>? ca,
            string client = "Browser", string? corr = null, string? details = null, string? ip = "203.0.113.9", string? place = "Pune, IN",
            string? deviceId = "dev-1", string? device = "ALEX-LAPTOP", string? req = "singleFactorAuthentication") =>
            new(id, t, app, client, corr ?? $"c0000000-0000-4000-8000-{id.PadLeft(12, '0')[^12..]}", id, SignInOutcome.For(code), code, reason, details, caStatus, ca, ip, place, deviceId, device, req);

        var compliant = new CaPolicyResult("Require compliant device (example)", "failure", ["compliantDevice"], []);
        var reportOnly = new CaPolicyResult("Report-only: block unknown locations (example)", "reportOnlyFailure", ["block"], []);
        var mfa = new CaPolicyResult("Require MFA for all users (example)", "success", ["mfa"], []);
        var none = new List<CaPolicyResult>();

        return new FakeSignInSource(
        [
            new(U(Alex, "Alex Example", "alex.example@example.com"), In,
            [
                Ev("1001", At(4, 58), "Microsoft Teams", 53000, "Device is not in required device state", "failure", [compliant, reportOnly], details: "The device is not compliant."),
                Ev("1002", At(5, 1), "Microsoft Teams", 50076, "Strong Authentication is required.", "success", [mfa], req: "multiFactorAuthentication"),
                Ev("1003", At(5, 4), "Microsoft Teams", 0, null, "success", [mfa], req: "multiFactorAuthentication"),
                Ev("1004", At(5, 20), "Microsoft Outlook", 0, null, "notApplied", none),
            ]),
            new(U(Priya, "Priya Example", "priya.example@example.com"), In,
            [
                Ev("2001", At(4, 55), "Microsoft Teams", 50126, "Invalid username or password.", "notApplied", none, ip: "203.0.113.20", place: "Mumbai, IN", deviceId: null, device: null),
            ]),
            new(U(Sam, "Sam Example", "sam.example@example.com"), In, []),
            new(U(Jordan, "Jordan Example", "jordan.example@example.com"), In,
                Enumerable.Range(0, 6).Select(i => Ev($"400{i}", At(4, 40 + i * 5), "Microsoft Teams", i % 2 == 0 ? 50126 : 0, i % 2 == 0 ? "Invalid username or password." : null, "notApplied", none)).ToList()),
            new(U(Morgan, "Morgan Example", "morgan.example@example.com"), [OtherGroup],
            [
                Ev("5001", At(4, 58), "Microsoft Teams", 53003, "Blocked by Conditional Access.", "failure", [compliant]),
            ]),
            new(U(Casey, "Casey Example", "casey.example@example.com"), In,
            [
                Ev("6001", At(4, 58), "Microsoft Teams", 53003, "Blocked by Conditional Access.", "failure", null),
            ], HideCaPolicies: true),
            new(U(Riley, "Riley Example", "riley.example@example.com"), In,
                Enumerable.Range(0, 5).Select(i => Ev($"700{i}", At(4, 40 + i * 3), "Microsoft Teams", 0, null, "notApplied", none)).ToList(), ThrottleAfter: 2),
            new(U(Alexis, "Alexis Example", "alexis.example@example.com"), In,
            [
                Ev("8001", At(4, 50), "Microsoft Teams", 0, null, "notApplied", none),
            ]),
        ]);
    }

    public Task<UserSearch> SearchUsersAsync(string query, CancellationToken ct)
    {
        UserReads++;
        var users = people.Select(p => p.User)
            .Where(u => u.DisplayName.StartsWith(query, StringComparison.OrdinalIgnoreCase) || u.UserPrincipalName.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .Take(10).ToList();
        return Task.FromResult(new UserSearch(users, SourceState.Ok, []));
    }

    public Task<UserFetch> GetUserAsync(string userId, CancellationToken ct)
    {
        UserReads++;
        return Task.FromResult(new UserFetch(Find(userId)?.User, SourceState.Ok, []));
    }

    public Task<GroupFetch> GroupIdsOfAsync(string userId, CancellationToken ct)
    {
        UserReads++;
        return Task.FromResult(new GroupFetch(Find(userId)?.GroupIds ?? [], SourceState.Ok, []));
    }

    public Task<SignInRead> ReadSignInsAsync(string userId, DateTimeOffset from, DateTimeOffset to, int maxEvents, CancellationToken ct)
    {
        SignInReads++;
        if (ForceState is { } forced)
            return Task.FromResult(new SignInRead([], forced, false, forced == SourceState.NoPermission ? ["AuditLog.Read.All"] : [], []));
        var p = Find(userId);
        var inWindow = (p?.Events ?? []).Where(e => e.TimeUtc >= from && e.TimeUtc <= to).OrderByDescending(e => e.TimeUtc).ToList();
        if (p?.HideCaPolicies == true) inWindow = inWindow.Select(e => e with { CaPolicies = null }).ToList();
        if (p?.ThrottleAfter is { } n && inWindow.Count > n)
            return Task.FromResult(new SignInRead(inWindow.Take(n).ToList(), SourceState.Throttled, false, [], ["Microsoft asked to wait 10 seconds before reading again."]));
        var truncated = inWindow.Count > maxEvents;
        return Task.FromResult(new SignInRead(inWindow.Take(maxEvents).ToList(), SourceState.Ok, truncated, [], []));
    }

    private Person? Find(string userId) => people.FirstOrDefault(p => string.Equals(p.User.Id, userId, StringComparison.OrdinalIgnoreCase));
}
