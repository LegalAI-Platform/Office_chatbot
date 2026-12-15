using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Microsoft.Extensions.Options;
using Office.Application.CaseStatus;
using Office.Application.Costs;
using Office.Application.Responders;
using Office.Application.Writing;

namespace Office.Infrastructure.Ai;

/// <summary>
/// v1.121 (B-04.1): a court decision of kind «أخرى» in one or two plain lines, through Anthropic (the writer's model, else the
/// classifier's). It is sent the decision's text alone, every number and date already out (<see cref="DecisionMask"/>); the code
/// checks the line it gives back before a word of it goes out. Never throws: the outcome says why there is no line.
/// </summary>
public sealed class AnthropicDecisionSimplifier(IOptions<HazemOptions> options, TimeProvider clock) : IDecisionSimplifier
{
    public const string PromptVersion = "simplify-v1";

    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(8);

    private const int MaxTokens = 400;

    private static readonly Lazy<string> Prompt = new(() =>
    {
        using var s = typeof(AnthropicDecisionSimplifier).Assembly.GetManifestResourceStream($"Office.Infrastructure.Ai.prompts.{PromptVersion}.md")
            ?? throw new InvalidOperationException($"embedded prompt {PromptVersion}.md is missing");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    private static readonly JsonObject Schema = new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new JsonArray("line"),
        ["properties"] = new JsonObject { ["line"] = new JsonObject { ["type"] = "string" } },
    };

    private AnthropicClient? _client;
    private string? _clientKey;

    public async Task<SimplifyOutcome> SimplifyAsync(string maskedText, HazemSettings settings, CancellationToken ct)
    {
        var o = options.Value;
        var model = settings.Get(Conversational.ModelKey) is { Length: > 0 } m && AiModels.IsClaude(m) ? m : o.AnthropicModel;
        if (string.IsNullOrWhiteSpace(o.AnthropicApiKey))
        {
            return new SimplifyOutcome(null, WriterOutcome.NoKey);
        }

        var started = clock.GetTimestamp();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(Budget);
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
                System = new List<TextBlockParam> { new() { Text = Prompt.Value, CacheControl = new CacheControlEphemeral() } },
                Messages = [new() { Role = Role.User, Content = "نص القرار:\n" + maskedText }],
                OutputConfig = new OutputConfig
                {
                    Effort = Effort.Low,
                    Format = new JsonOutputFormat
                    {
                        Schema = Schema.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)),
                    },
                },
            }, budget.Token);
            var usage = new AiUsage(AiUsageKind.Simplify, model, AnthropicReplyWriter.ModelTokens(response.Usage),
                (int)clock.GetElapsedTime(started).TotalMilliseconds);
            if (response.StopReason != "end_turn")
            {
                return new SimplifyOutcome(null, WriterOutcome.InvalidOutput, usage);
            }

            var content = response.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text;
            var line = Parse(content);
            return new SimplifyOutcome(line, line is null ? WriterOutcome.InvalidOutput : null, usage);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new SimplifyOutcome(null, WriterOutcome.Timeout);
        }
        catch (Exception ex) when (ex is AnthropicApiException or HttpRequestException or JsonException or InvalidOperationException)
        {
            return new SimplifyOutcome(null, WriterOutcome.Error);
        }
    }

    public static string? Parse(string? content)
    {
        try
        {
            return content is not null && JsonNode.Parse(content) is JsonObject o && o["line"] is JsonValue v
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
