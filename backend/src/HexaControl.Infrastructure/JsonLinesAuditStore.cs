using System.Globalization;
using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>
/// Append-only JSON-lines audit file (local) with a hash chain: every event carries the hash of the previous one.
/// This detects an edited or removed event in the middle of the log. It does NOT stop someone who can rewrite the whole file, and
/// it cannot see events cut off the end. Hosted deployments should write to immutable storage (for example Blob immutability).
///
/// Rotation: when an event arrives in a later month than the first event in the active file, the active file is renamed to
/// "name-yyyy-MM.ext" and the new file starts with the previous file's last hash, so the chain continues across files.
/// Trimming: with retentionDays above 0, rotated files whose newest event is older than that are deleted. The oldest remaining
/// file then starts the chain from its own first PrevHash. Zero (the default) keeps everything.
/// </summary>
public sealed class JsonLinesAuditStore : IAuditStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _path;
    private readonly int _retentionDays;
    private readonly Lock _gate = new();

    public JsonLinesAuditStore(string path, int retentionDays = 0)
    {
        _path = path;
        _retentionDays = Math.Max(0, retentionDays);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    public void Append(AuditEvent e)
    {
        lock (_gate)
        {
            RotateIfNeeded(e.Utc);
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
            var first = true;
            for (var i = 0; i < all.Count; i++)
            {
                var e = all[i];
                if (e.Hash is null) { prev = AuditHash.Genesis; continue; }   // events written before chaining existed
                if (first && _retentionDays > 0 && e.PrevHash is not null) prev = e.PrevHash;   // older files may have been trimmed: start from this event's own link
                first = false;
                if (e.PrevHash != prev || AuditHash.Compute(e.PrevHash ?? "", e) != e.Hash)
                    return new AuditVerification(false, all.Count, i, $"Audit trail integrity check failed at event {i + 1}: it was edited, or an earlier event was removed.");
                prev = e.Hash;
            }
            return new AuditVerification(true, all.Count, null, all.Count == 0 ? "No events yet." : "Audit trail verified: no edited or removed events found.");
        }
    }

    public void ClearForDemoReset()
    {
        lock (_gate)
        {
            foreach (var f in RotatedFiles()) File.Delete(f);
            if (File.Exists(_path)) File.Delete(_path);
        }
    }

    private string Stem => Path.GetFileNameWithoutExtension(_path);
    private string Ext => Path.GetExtension(_path);
    private string Dir => Path.GetDirectoryName(Path.GetFullPath(_path))!;

    /// <summary>Rotated files, oldest first. Names sort in time order: name-yyyy-MM.ext, then name-yyyy-MM_2.ext and so on.</summary>
    private List<string> RotatedFiles() =>
        Directory.EnumerateFiles(Dir, $"{Stem}-????-??*{Ext}")
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), $@"^{System.Text.RegularExpressions.Regex.Escape(Stem)}-\d{{4}}-\d{{2}}(_\d+)?{System.Text.RegularExpressions.Regex.Escape(Ext)}$"))
            .Order(StringComparer.Ordinal).ToList();

    private void RotateIfNeeded(DateTimeOffset incoming)
    {
        if (!File.Exists(_path)) return;
        var firstLine = File.ReadLines(_path).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
        if (firstLine is null) return;
        var first = JsonSerializer.Deserialize<AuditEvent>(firstLine, Json)!;
        string Key(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (string.CompareOrdinal(Key(first.Utc), Key(incoming)) >= 0) return;

        var target = Path.Combine(Dir, $"{Stem}-{Key(first.Utc)}{Ext}");
        for (var n = 2; File.Exists(target); n++) target = Path.Combine(Dir, $"{Stem}-{Key(first.Utc)}_{n}{Ext}");
        File.Move(_path, target);

        if (_retentionDays <= 0) return;
        var cutoff = incoming.AddDays(-_retentionDays);
        foreach (var f in RotatedFiles())
        {
            var lastLine = File.ReadLines(f).LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
            if (lastLine is null) { File.Delete(f); continue; }
            if (JsonSerializer.Deserialize<AuditEvent>(lastLine, Json)!.Utc < cutoff) File.Delete(f);
        }
    }

    private List<AuditEvent> ReadAll() =>
        RotatedFiles().Append(_path).Where(File.Exists)
            .SelectMany(f => File.ReadLines(f).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonSerializer.Deserialize<AuditEvent>(l, Json)!))
            .ToList();
}
