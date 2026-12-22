using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Diagnostics;
using Azure.Core;
using Microsoft.Extensions.Logging;

namespace HexaControl.Connectors.Graph;

/// <summary>Thrown for any Graph failure. Message never contains tokens or tenant payloads.</summary>
public sealed class GraphReadException(string message, HttpStatusCode? status = null, string? code = null, TimeSpan? retryAfter = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
    /// <summary>Graph's short error code (for example Authorization_RequestDenied), only when it matches a strict pattern. Never the message or payload.</summary>
    public string? Code { get; } = code;
    /// <summary>Retry-After from a 429, when Graph sent one.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>Per-call retry limits. Sign-in reads use small limits so a throttled call turns into a partial result instead of a long wait.</summary>
public sealed record GraphCallOptions(int ThrottleRetries = 4, int MaxWaitSeconds = 30)
{
    public static readonly GraphCallOptions Default = new();
}

/// <summary>Microsoft Graph reader (https://graph.microsoft.com).</summary>
public sealed class GraphReader(HttpClient http, TokenCredential? credential)
    : RestReader(http, credential, "https://graph.microsoft.com/.default");

/// <summary>Azure Resource Manager reader (https://management.azure.com), needs Azure RBAC Reader.</summary>
public sealed class ArmReader(HttpClient http, TokenCredential? credential)
    : RestReader(http, credential, "https://management.azure.com/.default");

/// <summary>Read-only REST client: GET with paging and 429 retry, plus one POST for reviewed read-only queries. The HttpClient pipeline carries ReadOnlyGuardHandler.</summary>
public abstract class RestReader(HttpClient http, TokenCredential? credential, string scope)
{
    private readonly string[] Scopes = [scope];
    private const int MaxPages = 200;

    public bool Configured => credential is not null;

    /// <summary>Optional. When set, slow calls and retries are logged (path only, never query strings, tokens or payloads).</summary>
    public ILogger? Log { get; set; }

    public Task<JsonElement> GetAsync(string path, CancellationToken ct, GraphCallOptions? options = null) => SendAsync(HttpMethod.Get, path, null, ct, options ?? GraphCallOptions.Default);

    /// <summary>For read-only query endpoints that need POST (Advanced Hunting, Resource Graph). ReadOnlyGuardHandler allows only those paths.</summary>
    public Task<JsonElement> QueryAsync(string path, string jsonBody, CancellationToken ct) => SendAsync(HttpMethod.Post, path, jsonBody, ct, GraphCallOptions.Default);

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, string? body, CancellationToken ct, GraphCallOptions options)
    {
        if (credential is null)
            throw new GraphReadException("Graph credentials are not configured (set Graph:ClientSecret via user-secrets, or a certificate).");

        var sw = Stopwatch.StartNew();
        for (var attempt = 0; ; attempt++)
        {
            var token = await credential.GetTokenAsync(new TokenRequestContext(Scopes), ct);
            using var req = new HttpRequestMessage(method, path);
            if (body is not null) req.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            // Needed for $count and advanced filters; harmless elsewhere.
            req.Headers.TryAddWithoutValidation("ConsistencyLevel", "eventual");
            using var res = await http.SendAsync(req, ct);

            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt < options.ThrottleRetries)
            {
                var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2 << attempt);
                Log?.LogWarning("Throttled (429) on {Path}; waiting {Wait}s (attempt {Attempt}).", PathOnly(path), (int)wait.TotalSeconds, attempt + 1);
                await Task.Delay(wait > TimeSpan.FromSeconds(options.MaxWaitSeconds) ? TimeSpan.FromSeconds(options.MaxWaitSeconds) : wait, ct);
                continue;
            }
            if ((int)res.StatusCode is 500 or 502 or 503 or 504 && attempt < 3)
            {
                // Graph returns transient 5xx now and then; reads are idempotent so a short retry is safe.
                Log?.LogWarning("HTTP {Status} on {Path}; retrying (attempt {Attempt}).", (int)res.StatusCode, PathOnly(path), attempt + 1);
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
                continue;
            }
            if (!res.IsSuccessStatusCode)
                throw new GraphReadException($"HTTP {(int)res.StatusCode} on {PathOnly(path)}{Hint(res.StatusCode)}", res.StatusCode,
                    await SafeErrorCodeAsync(res, ct), res.Headers.RetryAfter?.Delta);

            await using var s = await res.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct);
            if (sw.ElapsedMilliseconds > 1500) Log?.LogInformation("Slow call: {Path} took {Ms} ms.", PathOnly(path), sw.ElapsedMilliseconds);
            return doc.RootElement.Clone();
        }
    }

    /// <summary>Walks @odata.nextLink and yields each element of "value".</summary>
    public async IAsyncEnumerable<JsonElement> PageAsync(string path, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        string? next = path;
        for (var page = 0; next is not null && page < MaxPages; page++)
        {
            var root = await GetAsync(next, ct);
            if (root.TryGetProperty("value", out var value))
                foreach (var item in value.EnumerateArray()) yield return item;
            next = root.TryGetProperty("@odata.nextLink", out var n) ? n.GetString() : null;
        }
    }

    private static readonly System.Text.RegularExpressions.Regex CodePattern = new("^[A-Za-z0-9_.]{1,80}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Reads only error.code from a failed response, and only if it looks like a code. The message and the rest of the body are discarded.</summary>
    private static async Task<string?> SafeErrorCodeAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            await using var s = await res.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object
                && e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() is { } code && CodePattern.IsMatch(code))
                return code;
        }
        catch { /* not JSON, or unreadable: no code */ }
        return null;
    }

    private static string PathOnly(string p) => p.Split('?')[0];

    private static string Hint(HttpStatusCode c) => c switch
    {
        HttpStatusCode.Forbidden => " (missing permission, admin consent, Azure RBAC role, or licence)",
        HttpStatusCode.Unauthorized => " (token rejected)",
        _ => "",
    };
}
