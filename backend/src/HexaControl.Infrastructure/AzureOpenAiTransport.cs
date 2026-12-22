using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;
using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>Shared Azure OpenAI REST plumbing (URL, managed identity or key auth, status handling) for the advisor clients.</summary>
internal sealed class AzureOpenAiTransport(HttpClient http, AdvisorLlmOptions options, TokenCredential? credential)
{
    private const string TokenScope = "https://cognitiveservices.azure.com/.default";

    public async Task<string> PostAsync(JsonObject body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.Endpoint))
            throw new InvalidOperationException("AdvisorLlm:Endpoint is not configured.");

        var url = $"{BaseUrl(options.Endpoint)}/openai/deployments/{Uri.EscapeDataString(options.Deployment)}/chat/completions?api-version={Uri.EscapeDataString(options.ApiVersion)}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        await Authorise(req, ct);

        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"Azure OpenAI returned {(int)res.StatusCode}.", null, res.StatusCode);
        return await res.Content.ReadAsStringAsync(ct);
    }

    /// <summary>
    /// Accepts the resource endpoint as the Foundry portal shows it, including a trailing "/openai/v1" or "/openai",
    /// and reduces it to scheme + host, because the deployments URL is built here.
    /// </summary>
    public static string BaseUrl(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : endpoint.TrimEnd('/');

    private async Task Authorise(HttpRequestMessage req, CancellationToken ct)
    {
        if (options.UseManagedIdentity)
        {
            var token = await (credential ?? new DefaultAzureCredential()).GetTokenAsync(new TokenRequestContext([TokenScope]), ct);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(options.ApiKey))
                throw new InvalidOperationException("AdvisorLlm:ApiKey is required when UseManagedIdentity is false (use Key Vault or user-secrets).");
            req.Headers.Add("api-key", options.ApiKey);
        }
    }
}
