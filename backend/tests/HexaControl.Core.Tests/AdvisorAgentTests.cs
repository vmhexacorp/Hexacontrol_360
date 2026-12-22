using System.Text.Json;
using HexaControl.Core;
using HexaControl.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace HexaControl.Core.Tests;

public class AdvisorAgentTests
{
    private static readonly SeedData Seed = SeedLoader.Load(FindSeed());
    private static readonly AdvisorEngine Engine = new(Seed.Catalogue);

    private static string FindSeed()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "data", "seed"))) d = d.Parent;
        return Path.Combine(d!.FullName, "data", "seed");
    }

    private sealed class NullAudit : IAuditStore
    {
        public void Append(AuditEvent e) { }
        public IReadOnlyList<AuditEvent> List() => [];
        public void ClearForDemoReset() { }
    }

    /// <summary>Scripted model: decides each step from the messages so far.</summary>
    private sealed class ScriptedAgent(Func<int, IReadOnlyList<AgentMessage>, AgentTurn> script) : IAgentLlm
    {
        public int Steps;
        public List<IReadOnlyList<AgentMessage>> Seen = [];
        public Task<AgentTurn> StepAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<AgentToolDef> tools, CancellationToken ct)
        {
            Seen.Add(messages.ToList());
            return Task.FromResult(script(Steps++, messages));
        }
    }

    private sealed class FakeLlm : IAdvisorLlm
    {
        public int Calls;
        public Task<LlmSelection> SelectAsync(LlmPrompt p, CancellationToken ct) { Calls++; return Task.FromResult(new LlmSelection("recommend", "PA-01", "Fits.", null, 10)); }
        public Task<LlmNarration> NarrateAsync(NarrationPrompt p, CancellationToken ct) => throw new HttpRequestException("no narration");
    }

    private static (AdvisorChatService Chat, AdvisorLlmOptions Opts) Build(IAgentLlm agentLlm, IAdvisorLlm? llm = null, int maxSteps = 5)
    {
        var demo = new DemoService(Seed, Engine, new NullAudit(), TimeProvider.System);
        var opts = new AdvisorLlmOptions { Mode = AdvisorLlmModes.LlmWithFallback, AgentEnabled = true, AgentMaxSteps = maxSteps };
        var agent = new AdvisorAgent(demo, opts, TimeProvider.System, agentLlm);
        return (new AdvisorChatService(demo, opts, TimeProvider.System, NullLogger<AdvisorChatService>.Instance, llm ?? new FakeLlm(), agent), opts);
    }

    private static AgentTurn Call(string name, string args = "{}", string id = "c1") => new(null, [new AgentToolCall(id, name, args)], 10);
    private static AgentTurn Say(string text) => new(text, [], 10);
    private static ChatRequest Msg(string m) => new(m, null, null, null);

    [Fact]
    public async Task Agent_builds_a_plan_through_a_tool_and_answers_from_tool_data()
    {
        var llm = new ScriptedAgent((i, _) => i == 0
            ? Call("build_plan", """{"scenarioId":"PA-01"}""")
            : Say("This fits your Finance goal. Readiness is 82% and the plan is staged, so start in audit mode.\n- Review the prerequisite first."));
        var (chat, _) = Build(llm);

        var r = await chat.ChatAsync(Msg("Protect Finance documents from public AI websites"), "u1", default);

        Assert.Equal("agent", r.Source);
        Assert.Equal(LlmIntents.Recommend, r.Intent);
        Assert.Equal("PA-01", r.Result!.ScenarioId);          // plan comes from the engine, not the model
        Assert.Contains("Built a staged plan for PA-01", r.Steps!);
        Assert.Contains("Readiness is 82%", r.Message);
    }

    [Fact]
    public async Task Answer_with_an_invented_number_is_rejected_and_the_guarded_path_answers_instead()
    {
        var fallback = new FakeLlm();
        var llm = new ScriptedAgent((i, _) => i == 0 ? Call("get_posture_overview") : Say("About 9137 accounts are at risk."));
        var (chat, _) = Build(llm, fallback);

        var r = await chat.ChatAsync(Msg("Protect Finance documents from public AI websites"), "u1", default);

        Assert.NotEqual("agent", r.Source);
        Assert.Equal(1, fallback.Calls);
        Assert.Equal("PA-01", r.Result!.ScenarioId);
    }

    [Fact]
    public async Task Tool_arguments_are_validated_and_errors_are_returned_to_the_model_not_thrown()
    {
        var llm = new ScriptedAgent((i, _) => i switch
        {
            0 => Call("build_plan", """{"scenarioId":"DROP-TABLE"}"""),
            1 => Call("get_workload_findings", """{"workload":"../../etc/passwd"}""", "c2"),
            2 => Call("delete_everything", "{}", "c3"),
            3 => Call("build_plan", "not json", "c4"),
            _ => Say("I could not find a matching supported scenario, so I will not guess."),
        });
        var (chat, _) = Build(llm);

        var r = await chat.ChatAsync(Msg("do something odd"), "u1", default);

        Assert.Equal("agent", r.Source);
        Assert.Null(r.Result);
        var results = llm.Seen[^1].OfType<AgentToolResult>().Select(t => t.Content).ToList();
        Assert.Equal(4, results.Count);
        Assert.All(results, c => Assert.Contains("\"error\"", c));
    }

    [Fact]
    public async Task Every_tool_call_id_gets_a_reply_and_extra_calls_in_one_step_are_refused()
    {
        var many = new AgentTurn(null, Enumerable.Range(1, 6).Select(n => new AgentToolCall($"c{n}", "get_conflicts", "{}")).ToList(), 10);
        var llm = new ScriptedAgent((i, _) => i == 0 ? many : Say("Checked conflicts."));
        var (chat, _) = Build(llm);

        await chat.ChatAsync(Msg("Protect Finance documents from public AI websites"), "u1", default);

        var results = llm.Seen[^1].OfType<AgentToolResult>().ToList();
        Assert.Equal(6, results.Count);
        Assert.Equal(2, results.Count(t => t.Content.Contains("Too many tool calls")));
    }

    [Fact]
    public async Task Agent_that_never_finishes_hits_the_step_budget_and_falls_back()
    {
        var fallback = new FakeLlm();
        var llm = new ScriptedAgent((_, _) => Call("get_readiness"));
        var (chat, _) = Build(llm, fallback, maxSteps: 3);

        var r = await chat.ChatAsync(Msg("Protect Finance documents from public AI websites"), "u1", default);

        Assert.Equal(3, llm.Steps);
        Assert.NotEqual("agent", r.Source);
        Assert.Equal(1, fallback.Calls);
    }

    [Fact]
    public async Task Agent_failure_never_surfaces_to_the_admin_in_fallback_mode()
    {
        var llm = new ScriptedAgent((_, _) => throw new HttpRequestException("boom"));
        var (chat, _) = Build(llm);

        var r = await chat.ChatAsync(Msg("Protect Finance documents from public AI websites"), "u1", default);

        Assert.NotEqual("agent", r.Source);
        Assert.NotNull(r.Result);
    }

    [Fact]
    public async Task Tool_output_from_the_tenant_is_capped_and_cleaned()
    {
        var llm = new ScriptedAgent((i, _) => i == 0 ? Call("get_posture_overview") : Say("Checked your posture."));
        var (chat, _) = Build(llm);
        await chat.ChatAsync(Msg("How are we doing?"), "u1", default);

        var payload = llm.Seen[^1].OfType<AgentToolResult>().Single().Content;
        Assert.True(payload.Length <= new AdvisorLlmOptions().AgentToolResultMaxChars);
        Assert.DoesNotContain('\u0000', payload);
        using var doc = JsonDocument.Parse(payload);            // always valid JSON
        Assert.True(doc.RootElement.TryGetProperty("data", out _));
    }

    [Fact]
    public void Every_tool_is_read_only_by_name_and_takes_no_free_form_query()
    {
        var verbs = new[] { "create", "delete", "update", "set", "remove", "apply", "deploy", "enable", "disable", "write", "assign", "grant", "run", "exec" };
        foreach (var t in AdvisorAgent.Tools)
        {
            Assert.DoesNotContain(verbs, v => t.Name.Contains(v, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("\"query\"", t.ParametersSchemaJson);
            Assert.DoesNotContain("\"url\"", t.ParametersSchemaJson);
            // search_guidance reads only the static curated library (no tenant, no network); its one free-text argument must be length-bounded.
            if (t.Name == "search_guidance") Assert.Contains("\"maxLength\"", t.ParametersSchemaJson);
            Assert.Contains("\"additionalProperties\":false", t.ParametersSchemaJson);
        }
    }

    private static GuidanceIndex Library() => GuidanceLoader.Load(FindSeed());

    private static (AdvisorChatService Chat, FakeLlm Fallback) BuildWithGuidance(IAgentLlm agentLlm)
    {
        var demo = new DemoService(Seed, Engine, new NullAudit(), TimeProvider.System);
        var opts = new AdvisorLlmOptions { Mode = AdvisorLlmModes.LlmWithFallback, AgentEnabled = true };
        var fb = new FakeLlm();
        var agent = new AdvisorAgent(demo, opts, TimeProvider.System, agentLlm, Library());
        return (new AdvisorChatService(demo, opts, TimeProvider.System, NullLogger<AdvisorChatService>.Instance, fb, agent), fb);
    }

    [Fact]
    public async Task Guidance_answer_is_tiered_ai_suggested_and_carries_server_side_sources()
    {
        var llm = new ScriptedAgent((i, _) => i == 0
            ? Call("search_guidance", """{"topic":"report-only Conditional Access rollout"}""")
            : Say("AI-suggested guidance, not a validated plan. Microsoft describes report-only mode, which evaluates a policy without enforcing it. A Microsoft specialist should review this before anyone acts on it."));
        var (chat, _) = BuildWithGuidance(llm);

        var r = await chat.ChatAsync(Msg("How do I roll out Conditional Access safely?"), "u1", default);

        Assert.Equal("agent", r.Source);
        Assert.Equal(AnswerTiers.AiSuggested, r.Tier);
        Assert.Null(r.Result);
        Assert.NotEmpty(r.Sources!);
        Assert.All(r.Sources!, s => Assert.StartsWith("https://learn.microsoft.com/", s.Url));   // links come from the library, not the model
    }

    [Fact]
    public async Task A_validated_plan_wins_the_tier_even_when_guidance_was_also_read()
    {
        var llm = new ScriptedAgent((i, _) => i switch
        {
            0 => Call("build_plan", """{"scenarioId":"PA-01"}"""),
            1 => Call("search_guidance", """{"topic":"endpoint dlp"}""", "c2"),
            _ => Say("This fits. Readiness is 82%."),
        });
        var (chat, _) = BuildWithGuidance(llm);
        var r = await chat.ChatAsync(Msg("Protect Finance documents from public AI websites"), "u1", default);
        Assert.Equal(AnswerTiers.Validated, r.Tier);
        Assert.NotEmpty(r.Sources!);
    }

    [Theory]
    [InlineData("See http://evil.example/login for details.")]
    [InlineData("Read https://learn.microsoft.com/en-us/not-in-the-library for details.")]
    [InlineData("Go to www.evil.example now.")]
    public async Task A_link_the_model_wrote_that_the_library_did_not_return_is_rejected(string answer)
    {
        var llm = new ScriptedAgent((i, _) => i == 0 ? Call("search_guidance", """{"topic":"conditional access"}""") : Say("AI-suggested guidance, not a validated plan. " + answer));
        var (chat, fb) = BuildWithGuidance(llm);

        var r = await chat.ChatAsync(Msg("Protect Finance documents from public AI websites"), "u1", default);

        Assert.NotEqual("agent", r.Source);
        Assert.Equal(1, fb.Calls);
    }

    [Fact]
    public async Task Guidance_topic_is_length_bounded()
    {
        var llm = new ScriptedAgent((i, _) => i == 0
            ? Call("search_guidance", "{\"topic\":\"" + new string('a', 500) + "\"}")
            : Say("I could not look that up."));
        var (chat, _) = BuildWithGuidance(llm);
        await chat.ChatAsync(Msg("anything"), "u1", default);
        Assert.Contains("\"error\"", llm.Seen[^1].OfType<AgentToolResult>().Single().Content);
    }

    [Fact]
    public void Guidance_library_loads_with_only_https_microsoft_links_and_unique_ids()
    {
        var lib = Library();
        Assert.True(lib.Entries.Count >= 15);
        Assert.All(lib.Entries, e => { Assert.StartsWith("https://", e.Url); Assert.Equal("pending-SME", e.ReviewStatus); });
        Assert.Throws<InvalidOperationException>(() => new GuidanceIndex([new GuidanceEntry("X", "Entra", "t", "http://learn.microsoft.com/x", "s", [], "pending-SME")]));
        Assert.Throws<InvalidOperationException>(() => new GuidanceIndex([new GuidanceEntry("X", "Entra", "t", "https://evil.example/x", "s", [], "pending-SME")]));
        Assert.Throws<InvalidOperationException>(() => new GuidanceIndex([new GuidanceEntry("X", "Entra", "t", "https://learn.microsoft.com.evil.example/x", "s", [], "pending-SME")]));
        var dup = new GuidanceEntry("X", "Entra", "t", "https://learn.microsoft.com/x", "s", [], "pending-SME");
        Assert.Throws<InvalidOperationException>(() => new GuidanceIndex([dup, dup]));
    }

    [Fact]
    public void Suggestions_map_live_priorities_to_supported_scenarios()
    {
        var posture = Seed.Posture with
        {
            Priorities =
            [
                new Priority("Review Conditional Access exclusions", "Several policies are report-only", "High"),
                new Priority("7 privileged accounts without MFA", "Admins can sign in with a password alone", "Critical"),
                new Priority("Another admin gap", "Admin accounts without PIM", "High"),
            ],
        };
        var scenarios = Engine.Catalogue().Scenarios;

        var s = AdvisorSuggestions.Build(posture, scenarios);

        Assert.Equal("PA-02", s[0].ScenarioId);                      // Critical first
        Assert.Equal(s.Count, s.Select(x => x.ScenarioId).Distinct().Count());   // one card per scenario
        Assert.All(s, x => Assert.Contains(scenarios, sc => sc.Prompt == x.Prompt));
    }
}
