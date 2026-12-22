using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>Loads the curated guidance library (seed/guidance.json). A missing file means "no library", not a startup failure.</summary>
public static class GuidanceLoader
{
    private sealed record GuidanceFile(int SchemaVersion, GuidanceData Data);
    private sealed record GuidanceData(string Version, List<GuidanceEntry> Entries);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true };

    public static GuidanceIndex Load(string directory)
    {
        var path = Path.Combine(directory, "guidance.json");
        if (!File.Exists(path)) return GuidanceIndex.Empty;
        try
        {
            var f = JsonSerializer.Deserialize<GuidanceFile>(File.ReadAllText(path), Options) ?? throw new InvalidOperationException("file is empty");
            if (f.SchemaVersion != SeedLoader.SupportedSchemaVersion)
                throw new InvalidOperationException($"schemaVersion {f.SchemaVersion} is not supported (expected {SeedLoader.SupportedSchemaVersion})");
            return new GuidanceIndex(f.Data.Entries, f.Data.Version);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new InvalidOperationException($"Invalid seed file guidance.json: {e.Message}", e);
        }
    }
}
