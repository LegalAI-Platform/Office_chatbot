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
/// v1.122 (B-04.1, hazem.case_status_writer): one case of the answer in the AI's words, through Anthropic (the writer's model, else the
/// classifier's). It is sent the case's facts, every value already a placeholder (<see cref="CaseFacts"/>); the code checks the
/// message it gives back before a word of it goes out (<see cref="CaseFacts.Restore"/>). Never throws: the outcome says why not.
/// </summary>
public sealed class AnthropicCaseWriter(IOptions<HazemOptions> options, TimeProvider clock) : ICaseWriter
{
    public const string PromptVersion = "write-case-v1";

    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(12);

    private const int MaxTokens = 900;

    private static readonly Lazy<string> Prompt = new(() =>
    {
        using var s = typeof(AnthropicCaseWriter).Assembly.GetManifestResourceStream($"Office.Infrastructure.Ai.prompts.{PromptVersion}.md")
            ?? throw new InvalidOperationException($"embedded prompt {PromptVersion}.md is missing");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    private static readonly JsonObject Schema = new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new JsonArray("message"),
        ["properties"] = new JsonObject { ["message"] = new JsonObject { ["type"] = "string" } },
    };

    private AnthropicClient? _client;
    private string? _clientKey;

    public async Task<CaseWriteOutcome> WriteAsync(string facts, HazemSettings settings, CancellationToken ct)
    {
        var o = options.Value;
        var model = settings.Get(Conversational.ModelKey) is { Length: > 0 } m && AiModels.IsClaude(m) ? m : o.AnthropicModel;
        if (string.IsNullOrWhiteSpace(o.AnthropicApiKey))
        {
            return new CaseWriteOutcome(null, WriterOutcome.NoKey);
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
                Messages = [new() { Role = Role.User, Content = "وقائع القضية:\n" + facts }],
                OutputConfig = new OutputConfig
                {
                    Effort = Effort.Low,
                    Format = new JsonOutputFormat
                    {
                        Schema = Schema.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)),
                    },
                },
            }, budget.Token);
            var usage = new AiUsage(AiUsageKind.CaseWrite, model, AnthropicReplyWriter.ModelTokens(response.Usage),
                (int)clock.GetElapsedTime(started).TotalMilliseconds);
            if (response.StopReason != "end_turn")
            {
                return new CaseWriteOutcome(null, WriterOutcome.InvalidOutput, usage);
            }

            var content = response.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text;
            var message = Parse(content);
            return new CaseWriteOutcome(message, message is null ? WriterOutcome.InvalidOutput : null, usage);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new CaseWriteOutcome(null, WriterOutcome.Timeout);
        }
        catch (Exception ex) when (ex is AnthropicApiException or HttpRequestException or JsonException or InvalidOperationException)
        {
            return new CaseWriteOutcome(null, WriterOutcome.Error);
        }
    }

    public static string? Parse(string? content)
    {
        try
        {
            return content is not null && JsonNode.Parse(content) is JsonObject o && o["message"] is JsonValue v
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
