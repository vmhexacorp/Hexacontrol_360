using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>
/// Invented people and sign-ins for demo mode and tests (Connectors:Mode=Mock). Every name is fictional (example.com).
/// Alex Example has blocked Teams sign-ins because the device is not compliant; Priya Example has no sign-ins at all.
/// </summary>
public sealed class DemoDirectory : IDirectoryLookup
{
    public static readonly Guid AlexId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public static readonly Guid PriyaId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    public static readonly Guid FinanceId = Guid.Parse("33333333-3333-4333-8333-333333333333");
    public static readonly Guid LaptopId = Guid.Parse("44444444-4444-4444-8444-444444444444");

    private static readonly DirectoryEntity[] All =
    [
        new("user", AlexId.ToString(), "Alex Example", "alex.example@example.com"),
        new("user", PriyaId.ToString(), "Priya Example", "priya.example@example.com"),
        new("group", FinanceId.ToString(), "Finance Example", null),
        new("device", LaptopId.ToString(), "LAPTOP-EXAMPLE-01", "Windows"),
    ];

    public Task<LookupResult> SearchAsync(string type, string query, CancellationToken ct) =>
        Task.FromResult(new LookupResult(
            All.Where(e => e.Type == type && (e.Label.Contains(query, StringComparison.OrdinalIgnoreCase) || (e.Detail?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))).Take(10).ToList(), []));
}

public sealed class DemoSignInReader : ISignInReader
{
    public Task<SignInResult> ReadAsync(string userId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var limits = new List<string>
        {
            "Sample data: these sign-ins are invented for the demo.",
            "Only interactive sign-ins are read (Microsoft Graph v1.0).",
            "Microsoft keeps sign-in records for 7 days, or 30 days with Entra ID P1 or P2.",
        };
        if (!Guid.TryParse(userId, out var g) || g != DemoDirectory.AlexId) return Task.FromResult(new SignInResult([], [], limits, false, false));
        var span = to - from;
        DateTimeOffset At(double f) => from + span * f;
        var blocked = new[] { new AppliedPolicy("Require compliant device for Microsoft 365", "failure", ["compliantDevice"]) };
        var events = new List<SignInEvent>
        {
            new(At(0.30), "Microsoft Outlook", true, 0, null, "success", [new AppliedPolicy("Require compliant device for Microsoft 365", "success", ["compliantDevice"])], true, true, "Browser"),
            new(At(0.35), "Microsoft Teams", false, 53000, "Device is not in required device state: compliant", "failure", blocked, false, true, "Mobile Apps and Desktop clients"),
            new(At(0.36), "Microsoft Teams", false, 53000, "Device is not in required device state: compliant", "failure", blocked, false, true, "Mobile Apps and Desktop clients"),
            new(At(0.37), "Microsoft Teams Web Client", false, 53000, "Device is not in required device state: compliant", "failure", blocked, false, true, "Browser"),
        };
        return Task.FromResult(new SignInResult(events, [], limits, false, false));
    }
}

/// <summary>
/// Invented licences for demo mode and tests. "Finance Example" has 8 people: 4 on Microsoft 365 E5 (one with the Teams part switched off),
/// 2 on E3, 1 disabled account that still holds a licence, and 1 with no licence.
/// </summary>
public sealed class DemoLicenceReader : ILicenceReader
{
    public static readonly string E5 = "06ebc4ee-1bb5-47dd-8120-11324bc54e06", E3 = "05e9a617-0261-4cee-bb44-138d3ef5d965";
    public static readonly string TeamsPlan = "57ff2da0-773e-42df-b2af-ffb7a2317929";

    private static readonly IReadOnlyList<SkuInfo> Skus =
    [
        new(E5, "SPE_E5", new Dictionary<string, string> { [TeamsPlan] = "TEAMS1", ["eec0eb4f-6444-4f95-aba0-50c24d67f998"] = "AAD_PREMIUM_P2" }),
        new(E3, "SPE_E3", new Dictionary<string, string> { [TeamsPlan] = "TEAMS1" }),
    ];

    private static AssignedSku Lic(string sku, params string[] off) => new(sku, off);

    private static readonly LicenceMember[] Finance =
    [
        new("Finance User 1 Example", "finance.user1@example.com", true, [Lic(E5)]),
        new("Finance User 2 Example", "finance.user2@example.com", true, [Lic(E5, TeamsPlan)]),
        new("Finance User 3 Example", "finance.user3@example.com", true, [Lic(E5)]),
        new("Finance User 4 Example", "finance.user4@example.com", true, [Lic(E5)]),
        new("Finance User 5 Example", "finance.user5@example.com", true, [Lic(E3)]),
        new("Finance User 6 Example", "finance.user6@example.com", true, [Lic(E3)]),
        new("Finance Leaver Example", "finance.leaver@example.com", false, [Lic(E5)]),
        new("Finance New Starter Example", "finance.starter@example.com", true, []),
    ];

    private static List<string> Limits() => ["Sample data: these licences are invented for the demo.", "Only user accounts are listed. Devices, contacts and other group members are not."];

    public Task<LicenceSnapshot> ReadGroupAsync(string groupId, CancellationToken ct) =>
        Task.FromResult(Guid.TryParse(groupId, out var g) && g == DemoDirectory.FinanceId
            ? new LicenceSnapshot(Finance, Skus, [], Limits(), false, false)
            : new LicenceSnapshot([], Skus, [], Limits(), false, false));

    public Task<LicenceSnapshot> ReadUserAsync(string userId, CancellationToken ct) =>
        Task.FromResult(Guid.TryParse(userId, out var g) && g == DemoDirectory.AlexId
            ? new LicenceSnapshot([new LicenceMember("Alex Example", "alex.example@example.com", true, [Lic(E5)])], Skus, [], Limits(), false, false)
            : new LicenceSnapshot([new LicenceMember("Priya Example", "priya.example@example.com", true, [])], Skus, [], Limits(), false, false));
}

/// <summary>
/// Invented Windows devices for demo mode and tests: 12 devices. 8 compliant (one with no sync for 45 days), 2 not compliant (one never synced),
/// 1 in grace period, 1 unknown. "Finance Example" owns 5 of them (D1, D2, D7, D9, D11). Any other group has none.
/// </summary>
public sealed class DemoDeviceReader(TimeProvider clock) : IDeviceReader
{
    public Task<DeviceSnapshot> ReadWindowsAsync(string? groupId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        DeviceRecord D(int n, string state, double? daysAgo, string os = "10.0.26100.2314") =>
            new($"LAPTOP-EXAMPLE-{n:00}", $"user{n}@example.com", state, os, daysAgo is { } d ? now.AddDays(-d) : null);
        var all = new[]
        {
            D(1, "compliant", 0.2), D(2, "compliant", 1), D(3, "compliant", 2), D(4, "compliant", 0.5), D(5, "compliant", 3), D(6, "compliant", 1),
            D(7, "compliant", 45, "10.0.22631.3447"), D(8, "compliant", 4), D(9, "noncompliant", 2, "10.0.19045.4651"), D(10, "noncompliant", null, "10.0.19045.4651"),
            D(11, "inGracePeriod", 1), D(12, "unknown", 6),
        };
        var limits = new List<string> { "Sample data: these devices are invented for the demo.", "Only Windows devices that Intune manages are included.", "CSV only for now. An Excel file is not offered yet." };
        IReadOnlyList<DeviceRecord> list = groupId is null ? all
            : Guid.TryParse(groupId, out var g) && g == DemoDirectory.FinanceId ? new[] { all[0], all[1], all[6], all[8], all[10] } : [];
        return Task.FromResult(new DeviceSnapshot(list, [], limits, false, false));
    }
}
