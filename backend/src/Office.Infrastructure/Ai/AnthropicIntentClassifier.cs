using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using Microsoft.Extensions.Options;
using Office.Application.Responders;
using Office.Application.Understanding;

namespace Office.Infrastructure.Ai;

/// <summary>
/// v1.26: the same prompt (<see cref="OpenAiIntentClassifier.PromptVersion"/>) and the same closed lists through Anthropic's
/// Messages API, its output held to the schema (structured outputs). The prompt is cached (it is the same every turn); no
/// sampling parameter is sent (the API refuses them since 2026-10-21), the effort is low (a classification). Never throws for
/// an AI failure: the outcome says why. The key (HAZEM_ANTHROPIC_API_KEY) is never logged.
/// </summary>
public sealed class AnthropicIntentClassifier(IOptions<HazemOptions> options, TimeProvider clock) : IIntentClassifier
{
    public const string Provider = "anthropic";

    /// <summary>Enough for the JSON and the low-effort thinking before it.</summary>
    private const int MaxTokens = 2048;

    /// <summary>Total time for the call and its one retry, as for OpenAI.</summary>
    public TimeSpan Budget { get; init; } = OpenAiIntentClassifier.DefaultBudget;

    private static readonly Dictionary<string, JsonElement> Schema = BuildSchema();

    /// <summary>TASK 20 (v1.84): the same for the schema with the Urfi case as one list (hazem.urf_case_said on).</summary>
    private static readonly Dictionary<string, JsonElement> SchemaCaseSaid = BuildSchema(caseSaid: true);

    /// <summary>
    /// OpenAI's schema, with every nullable field («type: [string, null]», with or without its closed list) written as
    /// «anyOf: [string (the list), null]»: Anthropic refuses an enum under a type array. v1.73: the field keeps its own type
    /// («[integer, null]» is «anyOf: [integer, null]»).
    /// </summary>
    public static Dictionary<string, JsonElement> BuildSchema(bool caseSaid = false)
    {
        var schema = (JsonObject)(caseSaid ? OpenAiIntentClassifier.SchemaCaseSaid : OpenAiIntentClassifier.Schema).DeepClone();
        Nullables((JsonObject)schema["properties"]!);
        return schema.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value));
    }

    /// <summary>TASK 20 (v1.84): every level, so the fields of an array's objects (case_said) are written the same way.</summary>
    private static void Nullables(JsonObject properties)
    {
        foreach (var name in properties.Select(p => p.Key).ToList())
        {
            if (properties[name] is JsonObject { } nested && nested["items"] is JsonObject { } items && items["properties"] is JsonObject inner)
            {
                Nullables(inner);
            }

            if (properties[name] is not JsonObject { } field || field["type"] is not JsonArray)
            {
                continue;
            }

            // v1.73: the field's own type (an integer stays an integer: «picked» and the ages came back as text, and were lost)
            var type = ((JsonArray)field["type"]!).Select(t => (string?)t).FirstOrDefault(t => t is not null and not "null") ?? "string";
            var text = new JsonObject { ["type"] = type };
            if (field["enum"] is JsonArray values)
            {
                text["enum"] = new JsonArray(values.Where(v => v is not null).Select(v => v!.DeepClone()).ToArray());
            }

            properties[name] = new JsonObject { ["anyOf"] = new JsonArray(text, new JsonObject { ["type"] = "null" }) };
        }
    }

    private AnthropicClient? _client;
    private string? _clientKey;

    private static Office.Application.Costs.TokenUsage Tokens(Usage u) => AnthropicReplyWriter.ModelTokens(u);

    /// <summary>
    /// The prompt as the system block, cached for an hour (2026-12-22, the owner: «اه، جهّزه»). The prompt (about 18,500 tokens) is
    /// the same for every client, so one client's message keeps it warm for the next. With five minutes, 131 of the 349 calls of
    /// 2026-12-09…22 came too late and wrote it again (a quarter above the input price). An hour's write costs twice the input;
    /// replayed on the same calls it is about 25% less for the classifier if a read keeps the hour going (as it does for five
    /// minutes), and about 6% less if only a write starts it (Anthropic's page says it for five minutes only). Less either way.
    /// </summary>
    public static List<TextBlockParam> SystemPrompt(HazemSettings settings) =>
        [new() { Text = OpenAiIntentClassifier.PromptFor(settings), CacheControl = new CacheControlEphemeral { Ttl = Ttl.Ttl1h } }];

    public async Task<ClassifierOutcome> ClassifyAsync(string text, HazemSettings settings, CancellationToken ct)
    {
        var o = options.Value;
        var started = clock.GetTimestamp();
        ClassifierOutcome Done(RawClassification? answer, string? failure, int? input = null, int? output = null) =>
            new(answer, failure, o.AnthropicModel, OpenAiIntentClassifier.VersionFor(settings), (int)clock.GetElapsedTime(started).TotalMilliseconds,
                input, output);

        if (string.IsNullOrWhiteSpace(o.AnthropicApiKey))
        {
            return Done(null, ClassifierOutcome.NoKey);
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(OpenAiIntentClassifier.BudgetFor(Budget, settings));
        try
        {
            var response = await Client(o.AnthropicApiKey).Messages.Create(new MessageCreateParams
            {
                Model = o.AnthropicModel,
                MaxTokens = MaxTokens,
                System = SystemPrompt(settings),
                Messages = [new() { Role = Role.User, Content = text }],
                OutputConfig = new OutputConfig { Effort = Effort.Low, Format = new JsonOutputFormat { Schema = OpenAiIntentClassifier.CaseSaidOn(settings) ? SchemaCaseSaid : Schema } },
            }, budget.Token);

            var usage = response.Usage;
            var input = (int)(usage.InputTokens + (usage.CacheReadInputTokens ?? 0) + (usage.CacheCreationInputTokens ?? 0));
            if (response.StopReason != "end_turn")
            {
                return Done(null, ClassifierOutcome.InvalidOutput, input, (int)usage.OutputTokens) with { Tokens = Tokens(usage) }; // a refusal, or cut by max_tokens
            }

            var json = response.Content.Select(b => b.Value).OfType<TextBlock>().LastOrDefault()?.Text;
            var (answer, failure) = OpenAiIntentClassifier.Parse(json);
            return Done(answer, failure, input, (int)usage.OutputTokens) with { Tokens = Tokens(usage) };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Done(null, ClassifierOutcome.Timeout);
        }
        catch (Exception ex) when (ex is AnthropicApiException or HttpRequestException or JsonException or InvalidOperationException)
        {
            return Done(null, ClassifierOutcome.Error);
        }
    }

    /// <summary>One client per key (its connections are reused); one retry inside the budget.</summary>
    private AnthropicClient Client(string key)
    {
        if (_client is null || _clientKey != key)
        {
            _client = new AnthropicClient { ApiKey = key, MaxRetries = 1, BaseUrl = options.Value.AnthropicBaseUrl };
            _clientKey = key;
        }

        return _client;
    }
}

/// <summary>
/// v1.26: hazem.settings ai.provider picks who classifies (openai, the default, or anthropic). When it gives no answer
/// (no key, no credits, an error) the other one is asked in the same turn; a timeout is not asked again (the turn would
/// wait twice). The outcome's model says who answered.
/// </summary>
public sealed class RoutingIntentClassifier(IIntentClassifier openAi, IIntentClassifier anthropic) : IIntentClassifier
{
    public const string ProviderKey = "ai.provider";

    public async Task<ClassifierOutcome> ClassifyAsync(string text, HazemSettings settings, CancellationToken ct)
    {
        var anthropicFirst = settings.Get(ProviderKey) == AnthropicIntentClassifier.Provider;
        var (first, second) = anthropicFirst ? (anthropic, openAi) : (openAi, anthropic);
        var outcome = await first.ClassifyAsync(text, settings, ct);
        if (outcome.Answer is not null || outcome.FailureReason == ClassifierOutcome.Timeout || ct.IsCancellationRequested)
        {
            return outcome;
        }

        var other = await second.ClassifyAsync(text, settings, ct);
        return other.Answer is not null ? other with { LatencyMs = outcome.LatencyMs + other.LatencyMs } : outcome;
    }
}
