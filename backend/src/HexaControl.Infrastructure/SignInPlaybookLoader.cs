using System.Text.Json;
using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>Loads seed/signin-playbooks.json. A missing file means "no playbooks": codes are then shown as written, never explained. Links must be static https microsoft.com links.</summary>
public static class SignInPlaybookLoader
{
    private sealed record FileModel(int SchemaVersion, DataModel Data);
    private sealed record DataModel(string Version, Dictionary<string, PlaybookCategory> Categories, List<PlaybookEntry> Entries, PlaybookEntry Fallback);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true };

    public static SignInPlaybooks Load(string directory)
    {
        var path = Path.Combine(directory, "signin-playbooks.json");
        if (!File.Exists(path)) return SignInPlaybooks.Empty;
        try
        {
            var f = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(path), Options) ?? throw new InvalidOperationException("file is empty");
            if (f.SchemaVersion != SeedLoader.SupportedSchemaVersion) throw new InvalidOperationException($"schemaVersion {f.SchemaVersion} is not supported");
            var codes = f.Data.Entries.Select(e => e.Code).ToList();
            if (codes.Distinct().Count() != codes.Count) throw new InvalidOperationException("an error code appears twice");
            foreach (var (name, c) in f.Data.Categories)
                if (!SignInPlaybooks.IsSafeUrl(c.PortalUrl)) throw new InvalidOperationException($"category \"{name}\" has a link that is not a static https microsoft.com link");
            foreach (var e in f.Data.Entries)
                if (!f.Data.Categories.ContainsKey(e.Category)) throw new InvalidOperationException($"code {e.Code} uses an unknown category");
            return new SignInPlaybooks(f.Data.Entries, f.Data.Categories, f.Data.Fallback, f.Data.Version);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new InvalidOperationException($"Invalid seed file signin-playbooks.json: {e.Message}", e);
        }
    }
}
