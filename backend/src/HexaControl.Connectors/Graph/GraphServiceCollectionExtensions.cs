using Microsoft.Extensions.Logging;
using Azure.Core;
using Azure.Identity;
using HexaControl.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HexaControl.Connectors.Graph;

public static class GraphServiceCollectionExtensions
{
    /// <summary>Registers the live, read-only Graph posture source. The HttpClient pipeline always includes ReadOnlyGuardHandler.</summary>
    public static IServiceCollection AddGraphLiveConnectors(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<GraphOptions>(config.GetSection("Graph"));
        static HttpClient Guarded(string baseUrl) =>
            new(new ReadOnlyGuardHandler { InnerHandler = new SocketsHttpHandler() })
            { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(60) };
        services.AddSingleton(sp => new GraphReader(Guarded("https://graph.microsoft.com"), BuildCredential(sp.GetRequiredService<IOptions<GraphOptions>>().Value)) { Log = sp.GetService<ILoggerFactory>()?.CreateLogger("HexaControl.Graph") });
        services.AddSingleton(sp => new ArmReader(Guarded("https://management.azure.com"), BuildCredential(sp.GetRequiredService<IOptions<GraphOptions>>().Value)) { Log = sp.GetService<ILoggerFactory>()?.CreateLogger("HexaControl.Arm") });
        services.AddSingleton<ILivePostureSource, GraphPostureSource>();
        // Advisor investigations (Phase 2). Only used when Advisor:UserLevelEvidence is on and the caller is a Consultant or Product Admin.
        services.AddSingleton<ISignInReader>(sp => new GraphSignInReader(sp.GetRequiredService<GraphReader>()));
        services.AddSingleton<IDirectoryLookup>(sp => new GraphDirectoryLookup(sp.GetRequiredService<GraphReader>()));
        services.AddSingleton<ILicenceReader>(sp => new GraphLicenceReader(sp.GetRequiredService<GraphReader>()));
        services.AddSingleton<IDeviceReader>(sp => new GraphDeviceReader(sp.GetRequiredService<GraphReader>()));
        // ENG-002 sign-in investigation source. One shared limiter for the whole app (the reporting API is throttled per app and tenant).
        services.AddSingleton<ReportingLimiter>();
        services.AddSingleton<ISignInEvidenceSource>(sp => new GraphSignInSource(sp.GetRequiredService<GraphReader>(), sp.GetRequiredService<ReportingLimiter>()));
        services.AddSingleton<IDeviceEvidenceSource>(sp => new GraphDeviceEvidenceSource(sp.GetRequiredService<GraphReader>()));
        return services;
    }

    private static TokenCredential? BuildCredential(GraphOptions o)
    {
        if (string.IsNullOrWhiteSpace(o.TenantId) || string.IsNullOrWhiteSpace(o.ClientId)) return null;
        if (!string.IsNullOrWhiteSpace(o.CertificatePath))
            return new ClientCertificateCredential(o.TenantId, o.ClientId, o.CertificatePath);
        if (!string.IsNullOrWhiteSpace(o.ClientSecret))
            return new ClientSecretCredential(o.TenantId, o.ClientId, o.ClientSecret);
        return null;
    }
}
