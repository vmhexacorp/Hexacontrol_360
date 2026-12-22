namespace HexaControl.Connectors.Graph;

/// <summary>
/// Credentials for the read-only collector app. Prefer a certificate or managed identity.
/// ClientSecret is accepted for local development only and must come from user-secrets or an environment variable, never from appsettings.json.
/// </summary>
public sealed class GraphOptions
{
    public string? TenantId { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public string? CertificatePath { get; set; }
    /// <summary>Advisor scope id (finance, pilot) to the Entra group display name whose members are counted.</summary>
    public Dictionary<string, string> ScopeGroups { get; set; } = [];
    public int CacheSeconds { get; set; } = 300;
    /// <summary>How long a finished Purview audit-log query result is reused (audit queries are slow and asynchronous).</summary>
    public int AuditCacheMinutes { get; set; } = 360;
}
