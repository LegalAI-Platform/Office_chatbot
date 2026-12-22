using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Microsoft.Extensions.Options;
using Office.Application.Responders;
using Office.Application.Writing;

namespace Office.Infrastructure.Ai;

/// <summary>
/// v1.41 (TASK 17): the writer's prompt (Ai/prompts/{PromptVersion}.md) and what it is sent: the purpose, the approved text
/// (its facts the only ones it may use), how to call the client, and the conversation. The answer is {"reply": "…"}.
/// </summary>
public static class WriterPrompt
{
    public const string PromptVersion = "write-v4"; // v1.98: never says it is an assistant unless he asks. // v1.48: from_facts (v1.45 write-v2: the office facts, his question first, the gender)

    /// <summary>The whole call within this time (a written reply is never worth a late answer: the approved text goes).</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(6);

    private static readonly Lazy<string> Prompt = new(() =>
    {
        using var s = typeof(WriterPrompt).Assembly.GetManifestResourceStream($"Office.Infrastructure.Ai.prompts.{PromptVersion}.md")
            ?? throw new InvalidOperationException($"embedded prompt {PromptVersion}.md is missing");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    public static string Text => Prompt.Value;

    public static JsonObject Schema { get; } = new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new JsonArray("reply", "from_facts"),
        // v1.48: from_facts, true when his question was answered from «حقايق المكتب» (the office then needs no task for it)
        ["properties"] = new JsonObject { ["reply"] = new JsonObject { ["type"] = "string" }, ["from_facts"] = new JsonObject { ["type"] = "boolean" } },
    };

    /// <summary>The user message: everything the writer may know for this one reply.</summary>
    public static string Message(WriteRequest r)
    {
        var sb = new StringBuilder();
        sb.Append("PURPOSE: ").Append(r.Purpose).Append('\n');
        sb.Append("APPROVED TEXT (keep its meaning and its next step):\n").Append(r.Approved).Append('\n');
        sb.Append("OFFICE FACTS (with the approved text, the only facts you may use):\n").Append(r.Facts.Length > 0 ? r.Facts : "(none)").Append('\n');
        sb.Append("CLIENT: ").Append(r.Client).Append('\n');
        if (r.Before.Length > 0)
        {
            sb.Append("ALREADY SENT IN THIS TURN, just before your message (never repeat it; go on from it):\n").Append(r.Before).Append('\n');
        }

        // v1.112: an approved message goes right after the written one (the privacy line after a price): never say what it says
        if (r.After.Length > 0)
        {
            sb.Append("SENT RIGHT AFTER YOUR MESSAGE, exactly as written (never say what it says; leave that part to it):\n").Append(r.After).Append('\n');
        }

        sb.Append("CALL HIM: ").Append(r.Call.Length > 0 ? r.Call : "(no name: say «حضرتك»)").Append('\n');
        if (r.Feedback is { Length: > 0 })
        {
            sb.Append("YOUR PREVIOUS REPLY WAS REFUSED (never send it again; write the reply again, fixing exactly that and keeping the rest):\n")
                .Append(r.Feedback).Append('\n');
        }

        sb.Append("CONVERSATION (oldest first; the last line is his message you answer now):\n");
        foreach (var line in r.History)
        {
            sb.Append(line.FromClient ? "العميل: " : "حازم: ").Append(line.Text.Replace('\n', ' ')).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>v1.48: whether the writer says it answered his question from the office facts (false when unsure or absent).</summary>
    public static bool FromFacts(string? content)
    {
        try
        {
            return content is not null && JsonNode.Parse(content) is JsonObject o && o["from_facts"] is JsonValue v
                   && v.GetValueKind() == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The reply from the schema's object; null when the content is anything else.</summary>
    public static string? Parse(string? content)
    {
        try
        {
            return content is not null && JsonNode.Parse(content) is JsonObject o && o["reply"] is JsonValue v
                                       && v.GetValueKind() == JsonValueKind.String
                ? v.GetValue<string>()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>v1.41: the writer through Anthropic (the classifier's key), its output held to the schema.</summary>
public sealed class AnthropicReplyWriter(IOptions<HazemOptions> options, TimeProvider clock) : IReplyWriter
{
    /// <summary>v1.58: Anthropic's usage as a priced split. 2026-12-22: with the part of the cache write that lives an hour.</summary>
    public static Office.Application.Costs.TokenUsage ModelTokens(Usage u) =>
        new((int)u.InputTokens, (int)(u.CacheReadInputTokens ?? 0), (int)(u.CacheCreationInputTokens ?? 0), (int)u.OutputTokens,
            OneHourWrite(u));

    /// <summary>
    /// 2026-12-22: the tokens written to the cache for an hour (usage.cache_creation.ephemeral_1h_input_tokens). Only the cost
    /// report reads it, so a provider that leaves the split out (OpenRouter may) counts as five minutes instead of failing the call.
    /// </summary>
    private static int OneHourWrite(Usage u)
    {
        try
        {
            return (int)(u.CacheCreation?.Ephemeral1hInputTokens ?? 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return 0;
        }
    }

    private const int MaxTokens = 1024;
    private AnthropicClient? _client;
    private string? _clientKey;

    public async Task<WriterOutcome> WriteAsync(WriteRequest request, HazemSettings settings, CancellationToken ct)
    {
        var o = options.Value;
        var model = settings.Get(Conversational.ModelKey) is { Length: > 0 } m && Office.Application.Costs.AiModels.IsClaude(m) ? m : o.AnthropicModel;
        var started = clock.GetTimestamp();
        WriterOutcome Done(string? reply, string? failure, int? input = null, int? output = null) =>
            new(reply, failure, model, WriterPrompt.PromptVersion, (int)clock.GetElapsedTime(started).TotalMilliseconds, input, output);

        if (string.IsNullOrWhiteSpace(o.AnthropicApiKey))
        {
            return Done(null, WriterOutcome.NoKey);
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(WriterPrompt.Budget);
        try
        {
            if (_client is null || _clientKey != o.AnthropicApiKey)
            {
                _client = new AnthropicClient { ApiKey = o.AnthropicApiKey, MaxRetries = 0, BaseUrl = o.AnthropicBaseUrl };
                _clientKey = o.AnthropicApiKey;
            }

            var response = await _client.Messages.Create(new MessageCreateParams
            {
                Model = model,
                MaxTokens = MaxTokens,
                System = new List<TextBlockParam> { new() { Text = WriterPrompt.Text, CacheControl = new CacheControlEphemeral() } },
                Messages = [new() { Role = Role.User, Content = WriterPrompt.Message(request) }],
                OutputConfig = new OutputConfig
                {
                    Effort = Effort.Low,
                    Format = new JsonOutputFormat
                    {
                        Schema = WriterPrompt.Schema.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)),
                    },
                },
            }, budget.Token);
            var usage = response.Usage;
            var input = (int)(usage.InputTokens + (usage.CacheReadInputTokens ?? 0) + (usage.CacheCreationInputTokens ?? 0));
            if (response.StopReason != "end_turn")
            {
                return Done(null, WriterOutcome.InvalidOutput, input, (int)usage.OutputTokens) with { Tokens = ModelTokens(usage) };
            }

            var content = response.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text;
            var reply = WriterPrompt.Parse(content);
            return Done(reply, reply is null ? WriterOutcome.InvalidOutput : null, input, (int)usage.OutputTokens)
                with { FromFacts = WriterPrompt.FromFacts(content), Tokens = ModelTokens(usage) };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Done(null, WriterOutcome.Timeout);
        }
        catch (Exception ex) when (ex is AnthropicApiException or HttpRequestException or JsonException or InvalidOperationException)
        {
            return Done(null, WriterOutcome.Error);
        }
    }
}

/// <summary>v1.41: the writer through OpenAI Chat Completions (Structured Outputs), the classifier's key and client.</summary>
public sealed class OpenAiReplyWriter(IHttpClientFactory http, IOptions<HazemOptions> options, TimeProvider clock) : IReplyWriter
{
    public async Task<WriterOutcome> WriteAsync(WriteRequest request, HazemSettings settings, CancellationToken ct)
    {
        var o = options.Value;
        var model = settings.Get(Conversational.ModelKey) is { Length: > 0 } m && !Office.Application.Costs.AiModels.IsClaude(m) ? m : o.OpenAiModel;
        var started = clock.GetTimestamp();
        WriterOutcome Done(string? reply, string? failure, int? input = null, int? output = null) =>
            new(reply, failure, model, WriterPrompt.PromptVersion, (int)clock.GetElapsedTime(started).TotalMilliseconds, input, output);

        if (string.IsNullOrWhiteSpace(o.OpenAiApiKey))
        {
            return Done(null, WriterOutcome.NoKey);
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(WriterPrompt.Budget);
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, o.OpenAiBaseUrl.TrimEnd('/') + "/chat/completions")
            {
                Content = JsonContent.Create(new JsonObject
                {
                    ["model"] = model,
                    ["messages"] = new JsonArray(
                        new JsonObject { ["role"] = "system", ["content"] = WriterPrompt.Text },
                        new JsonObject { ["role"] = "user", ["content"] = WriterPrompt.Message(request) }),
                    ["response_format"] = new JsonObject
                    {
                        ["type"] = "json_schema",
                        ["json_schema"] = new JsonObject { ["name"] = "hazem_reply", ["strict"] = true, ["schema"] = WriterPrompt.Schema.DeepClone() },
                    },
                }),
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.OpenAiApiKey);
            using var response = await http.CreateClient(OpenAiIntentClassifier.HttpClientName).SendAsync(message, budget.Token);
            if (!response.IsSuccessStatusCode)
            {
                return Done(null, WriterOutcome.Error);
            }

            var body = await response.Content.ReadFromJsonAsync<JsonNode>(budget.Token);
            var content = body?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
            var reply = WriterPrompt.Parse(content);
            return Done(reply, reply is null ? WriterOutcome.InvalidOutput : null, (int?)body?["usage"]?["prompt_tokens"],
                (int?)body?["usage"]?["completion_tokens"]) with { FromFacts = WriterPrompt.FromFacts(content), Tokens = OpenAiIntentClassifier.OpenAiTokens(body?["usage"]) };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Done(null, WriterOutcome.Timeout);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or FormatException)
        {
            return Done(null, WriterOutcome.Error);
        }
    }
}

/// <summary>v1.41: ai.provider picks who writes first, as for the classifier; no answer → the other one (never after a timeout).</summary>
public sealed class RoutingReplyWriter(OpenAiReplyWriter openAi, AnthropicReplyWriter anthropic) : IReplyWriter
{
    public async Task<WriterOutcome> WriteAsync(WriteRequest request, HazemSettings settings, CancellationToken ct)
    {
        var anthropicFirst = settings.Get(RoutingIntentClassifier.ProviderKey) == AnthropicIntentClassifier.Provider;
        IReplyWriter first = anthropicFirst ? anthropic : openAi, second = anthropicFirst ? openAi : anthropic;
        var outcome = await first.WriteAsync(request, settings, ct);
        if (outcome.Reply is not null || outcome.FailureReason == WriterOutcome.Timeout || ct.IsCancellationRequested)
        {
            return outcome;
        }

        var other = await second.WriteAsync(request, settings, ct);
        return other.Reply is not null ? other with { LatencyMs = outcome.LatencyMs + other.LatencyMs } : outcome;
    }
}
