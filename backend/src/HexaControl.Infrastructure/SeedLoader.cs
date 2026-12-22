using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>Loads the Product-Owner-edited seed JSON. Fails fast with the file name on any problem.</summary>
public static class SeedLoader
{
    public const int SupportedSchemaVersion = 1;

    private sealed record SeedFile<T>(int SchemaVersion, T Data);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
    };

    public static SeedData Load(string directory)
    {
        if (!Directory.Exists(directory))
            throw new InvalidOperationException($"Seed directory not found: {directory}");

        T Read<T>(string file)
        {
            var path = Path.Combine(directory, file);
            if (!File.Exists(path)) throw new InvalidOperationException($"Seed file missing: {file}");
            try
            {
                var f = JsonSerializer.Deserialize<SeedFile<T>>(File.ReadAllText(path), Options)
                    ?? throw new InvalidOperationException("file is empty");
                if (f.SchemaVersion != SupportedSchemaVersion)
                    throw new InvalidOperationException($"schemaVersion {f.SchemaVersion} is not supported (expected {SupportedSchemaVersion})");
                return f.Data ?? throw new InvalidOperationException("'data' is missing");
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                throw new InvalidOperationException($"Invalid seed file {file}: {e.Message}", e);
            }
        }

        return new SeedData(
            Read<Tenant>("tenant.json"),
            Read<Posture>("posture.json"),
            Read<List<ConflictRow>>("conflicts.json"),
            Read<CatalogueData>("catalogue.json"),
            Read<ReadinessSeed>("readiness.json"),
            Read<PlanSeed>("plan.json"),
            Read<ApprovalSeed>("approval.json"),
            Read<List<ConnectorSeed>>("connectors.json"));
    }
}
