using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>
/// Append-only JSON-lines audit file (local) with a hash chain: every event carries the hash of the previous one.
/// This detects an edited or removed event in the middle of the log. It does NOT stop someone who can rewrite the whole file, and
/// it cannot see events cut off the end. Hosted deployments should write to immutable storage (for example Blob immutability).
/// </summary>
public sealed class JsonLinesAuditStore : IAuditStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _path;
    private readonly Lock _gate = new();

    public JsonLinesAuditStore(string path)
    {
        _path = path;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    public void Append(AuditEvent e)
    {
        lock (_gate)
        {
            var prev = ReadAll().LastOrDefault()?.Hash ?? AuditHash.Genesis;
            var chained = e with { PrevHash = prev, Hash = AuditHash.Compute(prev, e) };
            File.AppendAllText(_path, JsonSerializer.Serialize(chained, Json) + Environment.NewLine);
        }
    }

    public IReadOnlyList<AuditEvent> List() { lock (_gate) return ReadAll(); }

    public AuditVerification Verify()
    {
        lock (_gate)
        {
            var all = ReadAll();
            string prev = AuditHash.Genesis;
            for (var i = 0; i < all.Count; i++)
            {
                var e = all[i];
                if (e.Hash is null) { prev = AuditHash.Genesis; continue; }   // events written before chaining existed
                if (e.PrevHash != prev || AuditHash.Compute(e.PrevHash ?? "", e) != e.Hash)
                    return new AuditVerification(false, all.Count, i, $"Audit trail integrity check failed at event {i + 1}: it was edited, or an earlier event was removed.");
                prev = e.Hash;
            }
            return new AuditVerification(true, all.Count, null, all.Count == 0 ? "No events yet." : "Audit trail verified: no edited or removed events found.");
        }
    }

    public void ClearForDemoReset()
    {
        lock (_gate) if (File.Exists(_path)) File.Delete(_path);
    }

    private List<AuditEvent> ReadAll() =>
        !File.Exists(_path) ? [] :
        File.ReadLines(_path).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonSerializer.Deserialize<AuditEvent>(l, Json)!).ToList();
}
