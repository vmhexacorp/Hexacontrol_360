using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>Append-only JSON-lines log of change request snapshots. The latest line per id is the current state; earlier lines are history.</summary>
public sealed class JsonLinesChangeRequestStore : IChangeRequestStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _path;
    private readonly Lock _gate = new();

    public JsonLinesChangeRequestStore(string path)
    {
        _path = path;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    public void Append(ChangeRequest r) { lock (_gate) File.AppendAllText(_path, JsonSerializer.Serialize(r, Json) + Environment.NewLine); }

    public IReadOnlyList<ChangeRequest> List() { lock (_gate) return ReadAll().GroupBy(x => x.Id).Select(g => g.Last()).OrderByDescending(x => x.CreatedUtc).ToList(); }

    public ChangeRequest? Get(string id) { lock (_gate) return ReadAll().LastOrDefault(x => x.Id == id); }

    public void Clear() { lock (_gate) if (File.Exists(_path)) File.Delete(_path); }

    private List<ChangeRequest> ReadAll() =>
        !File.Exists(_path) ? [] :
        File.ReadLines(_path).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonSerializer.Deserialize<ChangeRequest>(l, Json)!).ToList();
}
