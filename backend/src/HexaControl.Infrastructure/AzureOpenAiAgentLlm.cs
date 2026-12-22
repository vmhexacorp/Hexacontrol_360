using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using HexaControl.Core;

namespace HexaControl.Infrastructure;

/// <summary>
/// Azure OpenAI function-calling client for the tool-using advisor agent. It only relays messages and tool definitions;
/// the tools themselves run in Core (AdvisorAgent) and are read-only. Server-side only.
/// </summary>
public sealed class AzureOpenAiAgentLlm(HttpClient http, AdvisorLlmOptions options, TokenCredential? credential = null) : IAgentLlm
{
    private readonly AzureOpenAiTransport transport = new(http, options, credential);

    public async Task<AgentTurn> StepAsync(IReadOnlyList<AgentMessage> messages, IReadOnlyList<AgentToolDef> tools, CancellationToken ct) =>
        Parse(await transport.PostAsync(BuildBody(messages, tools), ct));

    internal JsonObject BuildBody(IReadOnlyList<AgentMessage> messages, IReadOnlyList<AgentToolDef> tools)
    {
        var msgs = new JsonArray();
        foreach (var m in messages)
        {
            msgs.Add(m switch
            {
                AgentSystem s => new JsonObject { ["role"] = "system", ["content"] = s.Content },
                AgentUser u => new JsonObject { ["role"] = "user", ["content"] = u.Content },
                AgentToolResult t => new JsonObject { ["role"] = "tool", ["tool_call_id"] = t.CallId, ["content"] = t.Content },
                AgentAssistant a => Assistant(a),
                _ => throw new InvalidOperationException("Unknown agent message type."),
            });
        }

        var toolArr = new JsonArray();
        foreach (var t in tools)
        {
            toolArr.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = JsonNode.Parse(t.ParametersSchemaJson),
                },
            });
        }

        return new JsonObject
        {
            ["messages"] = msgs,
            ["tools"] = toolArr,
            ["tool_choice"] = "auto",
            ["max_completion_tokens"] = options.AgentMaxOutputTokens,
            ["reasoning_effort"] = options.AgentReasoningEffort,
        };
    }

    private static JsonObject Assistant(AgentAssistant a)
    {
        var o = new JsonObject { ["role"] = "assistant", ["content"] = a.Content };
        if (a.ToolCalls.Count > 0)
        {
            var calls = new JsonArray();
            foreach (var c in a.ToolCalls)
                calls.Add(new JsonObject
                {
                    ["id"] = c.Id, ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.ArgumentsJson },
                });
            o["tool_calls"] = calls;
        }
        return o;
    }

    internal static AgentTurn Parse(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var choice = root.GetProperty("choices")[0];
        if (choice.TryGetProperty("finish_reason", out var fr) && fr.GetString() is "length" or "content_filter")
            throw new InvalidOperationException($"Azure OpenAI finished with '{fr.GetString()}'.");

        var msg = choice.GetProperty("message");
        var text = msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        var calls = new List<AgentToolCall>();
        if (msg.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array)
            foreach (var t in tc.EnumerateArray())
            {
                var fn = t.GetProperty("function");
                calls.Add(new AgentToolCall(t.GetProperty("id").GetString() ?? "", fn.GetProperty("name").GetString() ?? "",
                    fn.TryGetProperty("arguments", out var args) && args.ValueKind == JsonValueKind.String ? args.GetString() ?? "{}" : "{}"));
            }
        var tokens = root.TryGetProperty("usage", out var u) && u.TryGetProperty("total_tokens", out var tt) ? tt.GetInt32() : 0;
        return new AgentTurn(text, calls, tokens);
    }
}
