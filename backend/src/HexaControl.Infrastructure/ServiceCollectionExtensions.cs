using HexaControl.Connectors.Graph;
using HexaControl.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HexaControl.Infrastructure;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers seed data, the advisor, audit store and demo service.
    /// Throws before the host starts if Live connectors are requested without explicit MVP approval (NFR-02).
    /// </summary>
    public static IServiceCollection AddHexaControl(this IServiceCollection services, IConfiguration config)
    {
        var mode = config["Connectors:Mode"] ?? "Mock";
        if (mode is not ("Mock" or "Live"))
            throw new InvalidOperationException($"Connectors:Mode must be 'Mock' or 'Live', got '{mode}'.");
        if (mode == "Live" && !config.GetValue<bool>("Mvp:AllowLiveConnectors"))
            throw new InvalidOperationException(
                "Connectors:Mode=Live requires Mvp:AllowLiveConnectors=true, which needs separate Product Owner and Security approval.");

        string Resolve(string key, string fallback)
        {
            var p = config[key] ?? fallback;
            return Path.IsPathRooted(p) ? p : Path.Combine(AppContext.BaseDirectory, p);
        }

        var seed = SeedLoader.Load(Resolve("Seed:Path", "data/seed"));
        services.AddSingleton(seed);
        services.AddSingleton(new AdvisorEngine(seed.Catalogue));
        services.AddSingleton(GuidanceLoader.Load(Resolve("Seed:Path", "data/seed")));
        services.AddSingleton<IAuditStore>(new JsonLinesAuditStore(Resolve("Audit:Path", "data/audit.jsonl"), config.GetValue<int>("Audit:RetentionDays")));
        services.AddSingleton(TimeProvider.System);
        var crOpts = new ChangeRequestOptions();
        config.GetSection("Approvals").Bind(crOpts);
        services.AddSingleton(crOpts);
        services.AddSingleton<IChangeRequestStore>(new JsonLinesChangeRequestStore(Resolve("Approvals:Path", "data/changes.jsonl")));
        if (mode == "Live") services.AddGraphLiveConnectors(config);
        else
        {
            // Demo mode: invented people and sign-ins so the investigation flow can be shown without a tenant.
            services.AddSingleton<IDirectoryLookup, DemoDirectory>();
            services.AddSingleton<ISignInReader, DemoSignInReader>();
            services.AddSingleton<ILicenceReader, DemoLicenceReader>();
            services.AddSingleton<IDeviceReader, DemoDeviceReader>();
            services.AddSingleton<ISignInEvidenceSource>(sp => FakeSignInSource.Standard(sp.GetRequiredService<TimeProvider>().GetUtcNow()));
            services.AddSingleton<IDeviceEvidenceSource, FakeDeviceEvidenceSource>();
        }

        // ENG-002 sign-in investigation. Access control and audit are registered first and are what every route goes through.
        var inv = new InvestigationOptions();
        config.GetSection("Investigations:SignIn").Bind(inv);
        inv.TenantId ??= config["Graph:TenantId"] ?? config["AzureAd:TenantId"];
        inv.RequireTenantClaim = (config["Auth:Mode"] ?? "Entra") != "Dev";
        services.AddSingleton(inv);
        services.AddSingleton(sp => new InvestigationAudit(sp.GetRequiredService<IAuditStore>(), inv, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new InvestigationAccess(inv, sp.GetRequiredService<InvestigationAudit>()));
        services.AddSingleton(sp => new SubjectScope(sp.GetRequiredService<ISignInEvidenceSource>(), inv));
        services.AddSingleton(sp => new CaseStore(inv, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(SignInPlaybookLoader.Load(Resolve("Seed:Path", "data/seed")));
        services.AddSingleton(sp => new SignInCaseService(sp.GetRequiredService<ISignInEvidenceSource>(), sp.GetRequiredService<SubjectScope>(),
            sp.GetRequiredService<CaseStore>(), sp.GetRequiredService<InvestigationAudit>(), inv, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<SignInPlaybooks>(), sp.GetService<IDeviceEvidenceSource>()));
        services.AddSingleton<AnswerStore>();
        services.AddSingleton(sp => new LicenceService(sp.GetRequiredService<ILicenceReader>(), sp.GetRequiredService<IAuditStore>(), sp.GetRequiredService<AnswerStore>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new DeviceService(sp.GetRequiredService<IDeviceReader>(), sp.GetRequiredService<IAuditStore>(), sp.GetRequiredService<AnswerStore>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new InvestigationService(sp.GetRequiredService<ISignInReader>(), sp.GetRequiredService<IAuditStore>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<DemoService>();
        services.AddSingleton<ChangeRequestService>();
        services.AddAdvisorLlm(config);
        return services;
    }

    /// <summary>
    /// Registers the chat service always (Deterministic mode needs no Azure resource). The Azure OpenAI client is
    /// registered only when Mode is Llm or LlmWithFallback, and fails at startup if it is misconfigured.
    /// </summary>
    public static IServiceCollection AddAdvisorLlm(this IServiceCollection services, IConfiguration config)
    {
        var opts = new AdvisorLlmOptions();
        config.GetSection("AdvisorLlm").Bind(opts);
        if (opts.Mode is not (AdvisorLlmModes.Deterministic or AdvisorLlmModes.Llm or AdvisorLlmModes.LlmWithFallback))
            throw new InvalidOperationException($"AdvisorLlm:Mode must be Deterministic, Llm or LlmWithFallback, got '{opts.Mode}'.");
        services.AddSingleton(opts);

        if (opts.Mode != AdvisorLlmModes.Deterministic)
        {
            if (!Uri.TryCreate(opts.Endpoint, UriKind.Absolute, out var ep) || ep.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("AdvisorLlm:Endpoint must be an https URL when AdvisorLlm:Mode is not Deterministic.");
            if (string.IsNullOrWhiteSpace(opts.Deployment))
                throw new InvalidOperationException("AdvisorLlm:Deployment is required when AdvisorLlm:Mode is not Deterministic.");
            if (!opts.UseManagedIdentity && string.IsNullOrWhiteSpace(opts.ApiKey))
                throw new InvalidOperationException("AdvisorLlm:ApiKey (Key Vault or user-secrets) is required when UseManagedIdentity is false.");
            services.AddHttpClient<IAdvisorLlm, AzureOpenAiAdvisorLlm>(c => c.Timeout = TimeSpan.FromSeconds(opts.TimeoutSeconds + 5));
            if (opts.AgentEnabled)
            {
                services.AddHttpClient<IAgentLlm, AzureOpenAiAgentLlm>(c => c.Timeout = TimeSpan.FromSeconds(opts.AgentTimeoutSeconds + 5));
                services.AddSingleton(sp => new AdvisorAgent(
                    sp.GetRequiredService<DemoService>(), opts, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IAgentLlm>(),
                    sp.GetService<GuidanceIndex>()));
            }
        }

        var features = new AdvisorFeatureOptions();
        config.GetSection("Advisor").Bind(features);
        services.AddSingleton(features);

        services.AddLogging();
        services.AddSingleton<AdvisorChatService>(sp => new AdvisorChatService(
            sp.GetRequiredService<DemoService>(), opts, sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AdvisorChatService>>(),
            sp.GetService<IAdvisorLlm>(), sp.GetService<AdvisorAgent>(), features, sp.GetService<InvestigationService>(), sp.GetService<LicenceService>(), sp.GetService<DeviceService>(), sp.GetService<InvestigationOptions>()));
        return services;
    }
}
