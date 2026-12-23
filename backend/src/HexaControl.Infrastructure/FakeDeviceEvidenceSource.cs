using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>Invented devices for demo mode and tests. Ids match the fake sign-ins ("dev-1" is Alex's laptop).</summary>
public sealed class FakeDeviceEvidenceSource : IDeviceEvidenceSource
{
    public SourceState? ForceState { get; set; }
    public int Calls { get; private set; }

    public Task<DeviceFetch> FindByEntraDeviceIdAsync(string id, CancellationToken ct)
    {
        Calls++;
        if (ForceState is { } s) return Task.FromResult(new DeviceFetch(s, null, false, s == SourceState.NoPermission ? ["DeviceManagementManagedDevices.Read.All"] : []));
        return Task.FromResult(id switch
        {
            "dev-1" => new DeviceFetch(SourceState.Ok, new DeviceInfo("noncompliant", "Windows", "10.0.22631", new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero)), false, []),
            "dev-ok" => new DeviceFetch(SourceState.Ok, new DeviceInfo("compliant", "Windows", "10.0.22631", null), false, []),
            "dev-dup" => new DeviceFetch(SourceState.Ok, null, true, []),
            _ => new DeviceFetch(SourceState.Ok, null, false, []),
        });
    }
}
