using System.Globalization;
using System.Net;
using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Connectors.Graph;

/// <summary>
/// Reads sign-in attempts for ONE user in a time range (GET only). Reads time, app, result, error code and reason, Conditional Access
/// result and device state. Never reads IP address, location or the user's name: the investigation does not need them.
/// </summary>
public sealed class GraphSignInReader(GraphReader graph) : ISignInReader
{
    private const int MaxRecords = 300;

    public async Task<SignInResult> ReadAsync(string userId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        // Both values are built here from validated types (a Guid and two dates), never from user text.
        if (!Guid.TryParse(userId, out var gid)) throw new ArgumentException("Invalid user id.");
        string D(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var filter = $"userId eq {ODataSafe.Literal(gid.ToString())} and createdDateTime ge {D(from)} and createdDateTime le {D(to)}";
        var path = $"/v1.0/auditLogs/signIns?$filter={Uri.EscapeDataString(filter)}&$top=100";

        var limits = new List<string>
        {
            "Only interactive sign-ins are read (Microsoft Graph v1.0). Non-interactive, service and managed-identity sign-ins are not included.",
            "Microsoft keeps sign-in records for 7 days, or 30 days with Entra ID P1 or P2.",
        };
        var events = new List<SignInEvent>();
        var truncated = false;
        try
        {
            await foreach (var e in graph.PageAsync(path, ct))
            {
                if (events.Count >= MaxRecords) { truncated = true; break; }
                events.Add(Map(e));
            }
        }
        catch (GraphReadException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            limits.Add("Reading sign-in logs also needs Entra ID P1 or P2.");
            return new SignInResult([], ["AuditLog.Read.All", "Directory.Read.All"], limits, false, false);
        }
        catch (GraphReadException ex)
        {
            limits.Add($"Microsoft Graph answered with an error ({(ex.Status is { } s ? (int)s : 0)}).");   // status only, never the payload
            return new SignInResult([], [], limits, false, true);
        }
        if (events.Any(e => e.Policies is null))
            limits.Add("Some records did not include which Conditional Access policies applied. Reading policy results usually needs the Policy.Read.All permission.");
        return new SignInResult(events, [], limits, truncated, false);
    }

    private static SignInEvent Map(JsonElement e)
    {
        string? Str(JsonElement el, string name) => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var status = e.TryGetProperty("status", out var s) ? s : default;
        var code = status.ValueKind == JsonValueKind.Object && status.TryGetProperty("errorCode", out var c) && c.TryGetInt32(out var n) ? n : 0;
        var at = DateTimeOffset.TryParse(Str(e, "createdDateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : DateTimeOffset.MinValue;

        List<AppliedPolicy>? policies = null;
        if (e.TryGetProperty("appliedConditionalAccessPolicies", out var ap) && ap.ValueKind == JsonValueKind.Array)
        {
            policies = [];
            foreach (var p in ap.EnumerateArray())
            {
                var controls = p.TryGetProperty("enforcedGrantControls", out var g) && g.ValueKind == JsonValueKind.Array
                    ? g.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
                policies.Add(new AppliedPolicy(Str(p, "displayName") ?? "Unnamed policy", Str(p, "result") ?? "unknown", controls));
            }
        }
        var dev = e.TryGetProperty("deviceDetail", out var d) ? d : default;
        bool? Bool(JsonElement el, string name) => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

        return new SignInEvent(at, Str(e, "appDisplayName") ?? "", code == 0, code, Str(status, "failureReason"),
            Str(e, "conditionalAccessStatus") ?? "notApplied", policies, Bool(dev, "isCompliant"), Bool(dev, "isManaged"), Str(e, "clientAppUsed"));
    }
}

/// <summary>Searches users, groups and devices by name for the @ picker (GET only, at most 10 results). Input is validated by LookupQuery first.</summary>
public sealed class GraphDirectoryLookup(GraphReader graph) : IDirectoryLookup
{
    public async Task<LookupResult> SearchAsync(string type, string query, CancellationToken ct)
    {
        var q = ODataSafe.Literal(query);
        var (path, perms) = type switch
        {
            "user" => ($"/v1.0/users?$filter={Uri.EscapeDataString($"startswith(displayName,{q}) or startswith(userPrincipalName,{q})")}&$select=id,displayName,userPrincipalName&$top=10", new[] { "User.Read.All" }),
            "group" => ($"/v1.0/groups?$filter={Uri.EscapeDataString($"startswith(displayName,{q})")}&$select=id,displayName&$top=10", ["Group.Read.All"]),
            "device" => ($"/v1.0/deviceManagement/managedDevices?$filter={Uri.EscapeDataString($"startswith(deviceName,{q})")}&$select=id,deviceName,operatingSystem&$top=10", ["DeviceManagementManagedDevices.Read.All"]),
            _ => throw new ArgumentException("Unknown type."),
        };
        try
        {
            var items = new List<DirectoryEntity>();
            var root = await graph.GetAsync(path, ct);
            if (root.TryGetProperty("value", out var value))
                foreach (var e in value.EnumerateArray().Take(10))
                {
                    string? S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    var id = S("id");
                    if (id is null) continue;
                    items.Add(type switch
                    {
                        "user" => new DirectoryEntity("user", id, S("displayName") ?? S("userPrincipalName") ?? id, S("userPrincipalName")),
                        "group" => new DirectoryEntity("group", id, S("displayName") ?? id, null),
                        _ => new DirectoryEntity("device", id, S("deviceName") ?? id, S("operatingSystem")),
                    });
                }
            return new LookupResult(items, []);
        }
        catch (GraphReadException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return new LookupResult([], perms);
        }
    }
}

/// <summary>Reads who holds which licence (GET only): a group's members, including nested groups, or one person, plus the tenant's licence catalogue.</summary>
public sealed class GraphLicenceReader(GraphReader graph) : ILicenceReader
{
    private const int MaxMembers = 5000;
    private const string Select = "id,displayName,userPrincipalName,accountEnabled,assignedLicenses";

    public async Task<LicenceSnapshot> ReadGroupAsync(string groupId, CancellationToken ct)
    {
        if (!Guid.TryParse(groupId, out var gid)) throw new ArgumentException("Invalid group id.");
        var members = new List<LicenceMember>();
        var truncated = false;
        try
        {
            await foreach (var e in graph.PageAsync($"/v1.0/groups/{gid}/transitiveMembers/microsoft.graph.user?$select={Select}&$top=100", ct))
            {
                if (members.Count >= MaxMembers) { truncated = true; break; }
                members.Add(Map(e));
            }
        }
        catch (GraphReadException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return new LicenceSnapshot([], [], ["GroupMember.Read.All", "User.Read.All"], Limits(), false, false);
        }
        catch (GraphReadException) { return new LicenceSnapshot([], [], [], Limits(), false, true); }
        return await WithSkusAsync(members, truncated, ct);
    }

    public async Task<LicenceSnapshot> ReadUserAsync(string userId, CancellationToken ct)
    {
        if (!Guid.TryParse(userId, out var uid)) throw new ArgumentException("Invalid user id.");
        try
        {
            var e = await graph.GetAsync($"/v1.0/users/{uid}?$select={Select}", ct);
            return await WithSkusAsync([Map(e)], false, ct);
        }
        catch (GraphReadException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return new LicenceSnapshot([], [], ["User.Read.All"], Limits(), false, false);
        }
        catch (GraphReadException) { return new LicenceSnapshot([], [], [], Limits(), false, true); }
    }

    private static List<string> Limits() =>
    [
        "Only user accounts are listed. Devices, contacts and other group members are not.",
        "A licence assigned through a group looks the same as one assigned directly.",
    ];

    private async Task<LicenceSnapshot> WithSkusAsync(List<LicenceMember> members, bool truncated, CancellationToken ct)
    {
        var skus = new List<SkuInfo>();
        var missing = new List<string>();
        try
        {
            var root = await graph.GetAsync("/v1.0/subscribedSkus?$select=skuId,skuPartNumber,servicePlans", ct);
            if (root.TryGetProperty("value", out var v))
                foreach (var s in v.EnumerateArray())
                {
                    string? S(JsonElement el, string n) => el.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
                    var id = S(s, "skuId");
                    if (id is null) continue;
                    var plans = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (s.TryGetProperty("servicePlans", out var sp) && sp.ValueKind == JsonValueKind.Array)
                        foreach (var p in sp.EnumerateArray())
                            if (S(p, "servicePlanId") is { } pid) plans[pid] = S(p, "servicePlanName") ?? pid;
                    skus.Add(new SkuInfo(id, S(s, "skuPartNumber") ?? id, plans));
                }
        }
        catch (GraphReadException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) { missing.Add("Organization.Read.All"); }
        catch (GraphReadException) { missing.Add("Organization.Read.All"); }   // treated the same: names are unavailable, counts are still right
        return new LicenceSnapshot(members, skus, missing, Limits(), truncated, false);
    }

    private static LicenceMember Map(JsonElement e)
    {
        string? S(string n) => e.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
        var licences = new List<AssignedSku>();
        if (e.TryGetProperty("assignedLicenses", out var al) && al.ValueKind == JsonValueKind.Array)
            foreach (var l in al.EnumerateArray())
            {
                var sku = l.TryGetProperty("skuId", out var sid) && sid.ValueKind == JsonValueKind.String ? sid.GetString() : null;
                if (sku is null) continue;
                var off = l.TryGetProperty("disabledPlans", out var dp) && dp.ValueKind == JsonValueKind.Array
                    ? dp.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
                licences.Add(new AssignedSku(sku, off));
            }
        var enabled = !e.TryGetProperty("accountEnabled", out var ae) || ae.ValueKind != JsonValueKind.False;
        return new LicenceMember(S("displayName") ?? S("userPrincipalName") ?? "(no name)", S("userPrincipalName") ?? "", enabled, licences);
    }
}

/// <summary>
/// Reads Windows devices managed by Intune (GET only): name, primary user, compliance state, OS version, last sync.
/// With a group, keeps only devices whose primary user is a member (nested groups included).
/// </summary>
public sealed class GraphDeviceReader(GraphReader graph) : IDeviceReader
{
    private const int MaxDevices = 5000, MaxMembers = 20000;
    // A fixed filter: nothing from the question is ever placed in it.
    private static readonly string Path =
        "/v1.0/deviceManagement/managedDevices?$filter=" + Uri.EscapeDataString("operatingSystem eq 'Windows'") +
        "&$select=id,deviceName,userId,userPrincipalName,osVersion,complianceState,lastSyncDateTime&$top=100";

    public async Task<DeviceSnapshot> ReadWindowsAsync(string? groupId, CancellationToken ct)
    {
        var limits = new List<string> { "Only Windows devices that Intune manages are included. Devices that are not enrolled do not appear.", "CSV only for now. An Excel file is not offered yet." };
        HashSet<string>? members = null;
        if (groupId is not null)
        {
            if (!Guid.TryParse(groupId, out var gid)) throw new ArgumentException("Invalid group id.");
            members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                await foreach (var m in graph.PageAsync($"/v1.0/groups/{gid}/transitiveMembers/microsoft.graph.user?$select=id&$top=100", ct))
                {
                    if (members.Count >= MaxMembers) break;
                    if (m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String) members.Add(id.GetString()!);
                }
            }
            catch (GraphReadException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                return new DeviceSnapshot([], ["GroupMember.Read.All"], limits, false, false);
            }
            catch (GraphReadException) { return new DeviceSnapshot([], [], limits, false, true); }
        }

        var devices = new List<DeviceRecord>();
        var truncated = false;
        try
        {
            await foreach (var d in graph.PageAsync(Path, ct))
            {
                string? S(string n) => d.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (members is not null && !(S("userId") is { } uid && members.Contains(uid))) continue;
                if (devices.Count >= MaxDevices) { truncated = true; break; }
                var sync = DateTimeOffset.TryParse(S("lastSyncDateTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) && t.Year > 1 ? t : (DateTimeOffset?)null;
                devices.Add(new DeviceRecord(S("deviceName") ?? "(no name)", S("userPrincipalName") ?? "", S("complianceState") ?? "unknown", S("osVersion") ?? "", sync));
            }
        }
        catch (GraphReadException ex) when (ex.Status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            limits.Add("Reading devices also needs an Intune licence.");
            return new DeviceSnapshot([], ["DeviceManagementManagedDevices.Read.All"], limits, false, false);
        }
        catch (GraphReadException) { return new DeviceSnapshot([], [], limits, false, true); }
        return new DeviceSnapshot(devices, [], limits, truncated, false);
    }
}
