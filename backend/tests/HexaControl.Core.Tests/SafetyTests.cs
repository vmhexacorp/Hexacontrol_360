using HexaControl.Connectors;
using HexaControl.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HexaControl.Core.Tests;

public class SafetyTests
{
    private sealed class OkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
    }

    private static HttpClient Guarded() => new(new ReadOnlyGuardHandler { InnerHandler = new OkHandler() })
    { BaseAddress = new Uri("https://graph.microsoft.com") };

    [Fact]
    public async Task Read_guard_allows_GET_and_the_hunting_query_POST()
    {
        using var c = Guarded();
        Assert.True((await c.GetAsync("/v1.0/users")).IsSuccessStatusCode);
        Assert.True((await c.PostAsync("/v1.0/security/runHuntingQuery", new StringContent("{}"))).IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("PATCH"), InlineData("DELETE"), InlineData("PUT"), InlineData("POST")]
    public async Task Read_guard_blocks_writes(string method)
    {
        using var c = Guarded();
        var req = new HttpRequestMessage(new HttpMethod(method), "/v1.0/users/1");
        await Assert.ThrowsAsync<InvalidOperationException>(() => c.SendAsync(req));
    }

    [Fact]
    public void Live_mode_without_explicit_approval_fails_before_host_start()
    {
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Connectors:Mode"] = "Live", ["Mvp:AllowLiveConnectors"] = "false",
        }).Build();
        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddHexaControl(cfg));
        Assert.Contains("AllowLiveConnectors", ex.Message);
    }

    [Fact]
    public void Invalid_seed_fails_fast_with_the_file_name()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        foreach (var f in Directory.GetFiles(FindSeed())) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        File.WriteAllText(Path.Combine(dir, "posture.json"), """{ "schemaVersion": 99, "data": {} }""");
        var ex = Assert.Throws<InvalidOperationException>(() => SeedLoader.Load(dir));
        Assert.Contains("posture.json", ex.Message);
    }

    private static string FindSeed()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "data", "seed"))) d = d.Parent;
        return Path.Combine(d!.FullName, "data", "seed");
    }

    [Fact]
    public void Connectors_project_contains_no_Graph_write_calls()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "HexaControl.Connectors"))) d = d.Parent;
        var files = Directory.GetFiles(Path.Combine(d!.FullName, "src", "HexaControl.Connectors"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.EndsWith("ReadOnlyGuardHandler.cs"));
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            Assert.DoesNotContain(".ReadWrite.", text);
            foreach (var call in new[] { ".PostAsync(", ".PatchAsync(", ".DeleteAsync(", ".PutAsync(" })
                Assert.DoesNotContain(call, text);
        }
    }
}
