using System.Globalization;
using System.Net;
using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Connectors.Graph;

/// <summary>
/// ENG-002 Phase 3. Looks one device up in Intune by its Entra device id (spec R2). GET only. The id must be a GUID before it
/// reaches the filter. Only compliance, operating system, version and last sync are read: no user, name or serial number.
/// </summary>
public sealed class GraphDeviceEvidenceSource(GraphReader graph) : IDeviceEvidenceSource
{
    private static readonly GraphCallOptions Quick = new(ThrottleRetries: 2, MaxWaitSeconds: 10);
    private const string Permission = "DeviceManagementManagedDevices.Read.All";

    public async Task<DeviceFetch> FindByEntraDeviceIdAsync(string entraDeviceId, CancellationToken ct)
    {
        if (!Guid.TryParse(entraDeviceId, out var id)) return new(SourceState.Ok, null, false, []);   // not an Entra device id: nothing to match
        if (!graph.Configured) return new(SourceState.ConnectorOff, null, false, []);
        var path = $"/v1.0/deviceManagement/managedDevices?$filter={Uri.EscapeDataString($"azureADDeviceId eq {ODataSafe.Literal(id.ToString())}")}&$select=complianceState,operatingSystem,osVersion,lastSyncDateTime&$top=2";
        try
        {
            var root = await graph.GetAsync(path, ct, Quick);
            var items = root.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList() : [];
            if (items.Count == 0) return new(SourceState.Ok, null, false, []);
            if (items.Count > 1) return new(SourceState.Ok, null, true, []);
            var d = items[0];
            DateTimeOffset? sync = Str(d, "lastSyncDateTime") is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
            return new(SourceState.Ok, new DeviceInfo(Clip(Str(d, "complianceState") ?? "unknown"), Clip(Str(d, "operatingSystem")), Clip(Str(d, "osVersion")), sync), false, []);
        }
        catch (GraphReadException ex) when (ex.Status == HttpStatusCode.TooManyRequests) { return new(SourceState.Throttled, null, false, []); }
        catch (GraphReadException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) { return new(SourceState.NoPermission, null, false, [Permission]); }
        catch (GraphReadException) { return new(SourceState.Failed, null, false, []); }
    }

    private static string? Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static string? Clip(string? s) => s is null ? null : s.Length > 64 ? s[..64] : s;
}
