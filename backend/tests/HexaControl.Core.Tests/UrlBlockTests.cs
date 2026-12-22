using System.Text.Json;
using HexaControl.Core;
using HexaControl.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace HexaControl.Core.Tests;

/// <summary>Phase 5 of the Policy Advisor spec: "Block example.com" (acceptance test 4). Invented identities only.</summary>
public class UrlBlockTests
{
    private static readonly SeedData Seed = SeedLoader.Load(FindSeed());
    private static readonly AdvisorEngine Engine = new(Seed.Catalogue);
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static string FindSeed()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "data", "seed"))) d = d.Parent;
        return Path.Combine(d!.FullName, "data", "seed");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private sealed class Audit : IAuditStore
    {
        public readonly List<AuditEvent> Events = [];
        public void Append(AuditEvent e) => Events.Add(e);
        public IReadOnlyList<AuditEvent> List() => Events;
        public void ClearForDemoReset() => Events.Clear();
    }
    private sealed class CountingLlm : IAdvisorLlm
    {
        public int Calls;
        public Task<LlmSelection> SelectAsync(LlmPrompt p, CancellationToken ct) { Calls++; throw new HttpRequestException("must not be called"); }
        public Task<LlmNarration> NarrateAsync(NarrationPrompt p, CancellationToken ct) { Calls++; throw new HttpRequestException("must not be called"); }
    }

    private static (AdvisorChatService Chat, CountingLlm Llm) Build()
    {
        var clock = new Clock(Now); var llm = new CountingLlm();
        var demo = new DemoService(Seed, Engine, new Audit(), clock);
        return (new AdvisorChatService(demo, new AdvisorLlmOptions { Mode = AdvisorLlmModes.LlmWithFallback }, clock, NullLogger<AdvisorChatService>.Instance, llm), llm);
    }

    private static ChatRequest Say(string text, AdvisorAnswer? prev = null) =>
        new(text, "finance", "audit-warn-block", null, null, "UTC", prev?.Context, prev?.RequestType);

    private static async Task<AdvisorAnswer> Ask(AdvisorChatService chat, string text, AdvisorAnswer? prev = null) =>
        (await chat.ChatAsync(Say(text, prev), "caller", default, canSeeUserLevel: false)).Answer!;

    // ---- Domain validation ----

    [Theory]
    [InlineData("example.com", "example.com", false)]
    [InlineData("EXAMPLE.com.", "example.com", false)]
    [InlineData("https://www.example.com/", "www.example.com", false)]
    [InlineData("https://example.com/a/b?x=1", "example.com", true)]
    [InlineData("example.com:8443", "example.com", false)]
    [InlineData("xn--bcher-kva.example", "xn--bcher-kva.example", false)]
    public void Valid_domains_are_normalised(string input, string expected, bool hadPath)
    {
        Assert.True(DomainName.TryParse(input, out var d, out var path));
        Assert.Equal(expected, d); Assert.Equal(hadPath, path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("localhost")]
    [InlineData("10.0.0.1")]
    [InlineData("user@example.com")]
    [InlineData("ftp://example.com")]
    [InlineData("example.com; drop")]
    [InlineData("exa mple.com")]
    [InlineData("-bad.example.com")]
    [InlineData("example.c0m")]
    [InlineData("example.com:99999")]
    public void Anything_that_is_not_a_plain_host_name_is_refused(string input) => Assert.False(DomainName.TryParse(input, out _, out _));

    [Fact]
    public void A_domain_is_found_in_a_sentence_but_an_email_address_is_not_a_domain()
    {
        Assert.True(DomainName.TryFind("please block https://example.com/login now", out var d, out _)); Assert.Equal("example.com", d);
        Assert.False(DomainName.TryFind("email alex@example.com about it", out _, out _));
    }

    [Theory]
    [InlineData("login.microsoftonline.com", true)]
    [InlineData("microsoft.com", true)]
    [InlineData("contoso.sharepoint.com", true)]
    [InlineData("notmicrosoft.com", false)]
    [InlineData("example.com", false)]
    public void Core_Microsoft_domains_are_protected(string d, bool expected) => Assert.Equal(expected, DomainName.IsProtected(d));

    // ---- Acceptance test 4 ----

    [Fact]
    public async Task Block_example_com_asks_scope_then_goal_then_strictness_then_gives_a_draft_without_calling_the_AI()
    {
        var (chat, llm) = Build();

        var q1 = await Ask(chat, "Block example.com");
        Assert.Equal(AnswerStatus.NeedsClarification, q1.Status);
        Assert.Contains("Which devices", q1.Headline);
        Assert.Equal(3, q1.NextActions.Count);
        Assert.Equal("example.com", q1.Context.Domain);

        var q2 = await Ask(chat, q1.NextActions[0].Value, q1);
        Assert.Contains("What do you want to achieve", q2.Headline);
        Assert.Equal("finance", q2.Context.ScopeId);

        var q3 = await Ask(chat, "Stop people opening it", q2);
        Assert.Contains("How strict", q3.Headline);
        Assert.Equal(["Audit → Warn → Block", "Audit only", "Block with override"], q3.NextActions.Select(a => a.Value).ToArray());

        var done = await Ask(chat, "Audit only", q3);
        Assert.Equal(RequestTypes.ChangeDraft, done.RequestType);
        Assert.Equal(AnswerStatus.Answered, done.Status);
        var policy = done.Blocks.Single(b => b.Kind == "PolicyDraft").Policy!;
        Assert.Equal("PA-11", policy.ScenarioId);
        Assert.Equal("example.com", policy.Target);
        Assert.Equal("audit-only", policy.EnforcementMode.Id);
        Assert.Equal("draft-pending-SME", policy.Status);
        Assert.Contains("Block access to example.com", policy.Objective);
        Assert.All(policy.Recommendations, r => Assert.DoesNotContain("{target}", r.Action));
        Assert.All(policy.ValidationTests, t => Assert.DoesNotContain("{target}", t));
        Assert.Contains(policy.ValidationTests, t => t.Contains("example.com"));
        Assert.Contains(policy.Conflicts, c => c.Contains("whole domain"));            // domain level outside Edge
        Assert.Contains(policy.Conflicts, c => c.Contains("take a while"));            // propagation delay
        Assert.Contains(policy.Conflicts, c => c.Contains("not onboarded"));           // unmanaged devices
        Assert.Contains(policy.Recommendations.SelectMany(r => r.Prerequisites), p => p.Contains("Defender for Endpoint"));
        Assert.Equal(["Audit", "Validate false positives"], policy.Rollout.Select(r => r.Stage).ToArray());

        var checks = done.Blocks.Single(b => b.Title!.StartsWith("Before anyone applies")).Table!;
        Assert.Equal(7, checks.Rows.Count);
        Assert.All(checks.Rows, r => { Assert.Equal("Unknown", r[1]); Assert.False(string.IsNullOrWhiteSpace(r[2])); });   // never claimed as checked
        Assert.Contains(checks.Rows, r => r[0].Contains("Custom network indicators"));
        Assert.Contains(checks.Rows, r => r[0].Contains("existing indicator") || r[0].Contains("An existing indicator"));
        Assert.Contains(done.Unknowns, u => u.Contains("None of the checks"));
        Assert.Contains(done.NextActions, a => a is { Kind: "draft", Value: "PA-11" });
        Assert.Equal(0, llm.Calls);
    }

    [Fact]
    public async Task A_stated_goal_and_a_picked_answer_skip_the_questions_already_answered()
    {
        var (chat, _) = Build();
        var q1 = await Ask(chat, "Stop people visiting example.com");
        Assert.Contains("Which devices", q1.Headline);
        Assert.Equal("access", q1.Context.Goal);
        var q2 = await Ask(chat, q1.NextActions[1].Value, q1);
        Assert.Contains("How strict", q2.Headline);                                      // goal was already given
        Assert.Equal("pilot", q2.Context.ScopeId);
    }

    [Fact]
    public async Task A_new_domain_starts_the_flow_again()
    {
        var (chat, _) = Build();
        var q1 = await Ask(chat, "Block example.com");
        var q2 = await Ask(chat, q1.NextActions[0].Value, q1);
        var again = await Ask(chat, "Block example.org", q2);
        Assert.Equal("example.org", again.Context.Domain);
        Assert.Null(again.Context.ScopeId);
        Assert.Contains("Which devices", again.Headline);
    }

    [Fact]
    public async Task Without_a_domain_it_asks_for_one_and_never_guesses()
    {
        var (chat, _) = Build();
        var q = await Ask(chat, "Block a website");
        Assert.Equal(AnswerStatus.NeedsClarification, q.Status);
        Assert.Contains("Which website or domain", q.Headline);
        var next = await Ask(chat, "example.com", q);
        Assert.Contains("Which devices", next.Headline);
        Assert.Equal("example.com", next.Context.Domain);
    }

    [Fact]
    public async Task A_goal_of_stopping_uploads_is_sent_to_data_protection_not_drafted_as_a_block()
    {
        var (chat, _) = Build();
        var a = await Ask(chat, "Block sensitive files being uploaded to example.com");
        Assert.DoesNotContain(a.Blocks, b => b.Kind == "PolicyDraft");
        Assert.Contains("Purview", a.Headline);
        Assert.Contains(a.NextActions, n => n.Value.Contains("public AI websites"));
    }

    [Theory]
    [InlineData("Block login.microsoftonline.com")]
    [InlineData("Block contoso.sharepoint.com")]
    public async Task Core_Microsoft_services_are_refused(string text)
    {
        var (chat, _) = Build();
        var a = await Ask(chat, text);
        Assert.Equal(AnswerStatus.Unsupported, a.Status);
        Assert.DoesNotContain(a.Blocks, b => b.Kind == "PolicyDraft");
        Assert.Contains("core Microsoft service", a.Headline);
    }

    [Fact]
    public async Task A_tampered_context_cannot_smuggle_in_a_scope_a_mode_or_a_domain()
    {
        var (chat, _) = Build();
        var bad = new AnswerContext(Topic: "urlblock", Domain: "example.com; drop table", Goal: "access", ScopeId: "nope", ModeId: "nope");
        var a = (await chat.ChatAsync(new ChatRequest("go on", null, null, null, null, "UTC", bad, RequestTypes.ChangeDraft), "c", default)).Answer!;
        Assert.Equal(AnswerStatus.NeedsClarification, a.Status);
        Assert.Contains("Which website or domain", a.Headline);                               // the bad domain is dropped, not trusted
        var half = new AnswerContext(Topic: "urlblock", Domain: "example.com", Goal: "access", ScopeId: "nope", ModeId: "nope");
        var b = (await chat.ChatAsync(new ChatRequest("go on", null, null, null, null, "UTC", half, RequestTypes.ChangeDraft), "c", default)).Answer!;
        Assert.Contains("Which devices", b.Headline);
    }

    [Fact]
    public async Task How_to_questions_stay_documentation_and_are_not_pulled_into_the_flow()
    {
        var (chat, _) = Build();
        var r = await chat.ChatAsync(Say("How do I block a URL in Defender?"), "c", default);
        Assert.DoesNotContain("Which devices", r.Answer?.Headline ?? "");
        Assert.DoesNotContain(r.Answer?.Blocks ?? [], b => b.Kind == "PolicyDraft" && b.Policy?.ScenarioId == "PA-11");
    }

    // ---- Engine and approval ----

    [Fact]
    public void The_engine_needs_a_valid_target_and_ignores_one_for_other_scenarios()
    {
        Assert.Throws<ArgumentException>(() => Engine.Analyse(new AdvisorRequest("PA-11", null, "finance", "audit-only"), Now));
        Assert.Throws<ArgumentException>(() => Engine.Analyse(new AdvisorRequest("PA-11", null, "finance", "audit-only", "bad host!"), Now));
        Assert.Throws<ArgumentException>(() => Engine.Analyse(new AdvisorRequest("PA-11", null, "finance", "audit-only", "microsoft.com"), Now));
        Assert.Null(Engine.Analyse(new AdvisorRequest("PA-01", null, "finance", "audit-only", "example.com"), Now).Target);
        Assert.Equal("Block example.com", Engine.Draft(new AdvisorRequest("PA-11", null, "finance", "audit-only", "https://example.com/x")).Name);
    }

    [Fact]
    public void The_AI_never_sees_the_block_scenario_as_a_choice()
    {
        Assert.Contains(Engine.Catalogue().Scenarios, s => s.ScenarioId == "PA-11");
        Assert.DoesNotContain("{target}", Engine.Catalogue().Scenarios.Single(s => s.ScenarioId == "PA-11").Objective);
    }

    [Fact]
    public async Task Sending_it_for_approval_carries_the_domain_into_the_hashed_package()
    {
        var audit = new Audit(); var store = new InMemoryChangeRequestStore();
        var demo = new DemoService(Seed, Engine, audit, new Clock(Now));
        var svc = new ChangeRequestService(demo, audit, store, new ChangeRequestOptions(), new Clock(Now));

        await Assert.ThrowsAsync<ArgumentException>(() => svc.SubmitAsync("a", "Alice", new SubmitChangeRequest("PA-11", "finance", "audit-only", null), default));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.SubmitAsync("a", "Alice", new SubmitChangeRequest("PA-11", "finance", "audit-only", null, "x y"), default));

        var one = await svc.SubmitAsync("a", "Alice", new SubmitChangeRequest("PA-11", "finance", "audit-only", "pilot", "https://Example.com/path"), default);
        Assert.Equal("example.com", one.Package.Target);
        Assert.Equal("Block example.com", one.Package.Name);
        Assert.True(one.Package.DraftPendingSme);
        Assert.Contains(one.Package.Evidence, e => e.Contains("example.com"));
        Assert.Contains("custom network indicator for example.com", one.Package.Rollback);
        Assert.Equal(ChangeRequestService.HashOf(one.Package), one.PackageHash);

        var two = await svc.SubmitAsync("a", "Alice", new SubmitChangeRequest("PA-11", "finance", "audit-only", "pilot", "example.org"), default);
        Assert.NotEqual(one.PackageHash, two.PackageHash);                                  // a different site is a different request
        Assert.DoesNotContain("example", JsonSerializer.Serialize(audit.Events.Select(e => e.Decision)));
    }
}
