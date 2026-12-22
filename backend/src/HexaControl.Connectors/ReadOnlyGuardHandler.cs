namespace HexaControl.Connectors;

/// <summary>
/// Defence in depth for Phase 2 live connectors: blocks every outbound call that is not a read.
/// Register on the Graph HttpClient pipeline. Avoid Graph $batch (a POST) unless sub-requests are inspected.
/// </summary>
public sealed class ReadOnlyGuardHandler : DelegatingHandler
{
    // Reads that happen to need POST. Keep this list tiny and reviewed.
    private static readonly HashSet<string> AllowedPosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "/v1.0/security/runHuntingQuery",                       // Defender Advanced Hunting (read-only KQL)
        "/providers/Microsoft.ResourceGraph/resources",         // Azure Resource Graph (read-only KQL)
        "/beta/security/auditLog/queries",                      // Purview audit search: creates a query object, returns counts only (reviewed exception)
    };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var ok = request.Method == HttpMethod.Get
                 || (request.Method == HttpMethod.Post && AllowedPosts.Contains(path));
        if (!ok) throw new InvalidOperationException($"Blocked non-read call: {request.Method} {path}");
        return base.SendAsync(request, cancellationToken);
    }
}
