using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Office.Application.CaseStatus;
using Office.Application.Responders;
using Office.Application.Understanding;

namespace Office.Infrastructure.Ai;

/// <summary>
/// T-07/T-08: OpenAI Chat Completions with Structured Outputs (strict JSON schema), temperature 0.
/// Receives text only (built by AiInput, T-09). Never throws for an AI failure: the outcome says why.
/// The key (HAZEM_OPENAI_API_KEY) is never logged; this HttpClient has no loggers.
/// </summary>
public sealed class OpenAiIntentClassifier(HttpClient http, IOptions<HazemOptions> options, IHostEnvironment env, TimeProvider clock)
    : IIntentClassifier
{
    public const string HttpClientName = "openai";
    /// <summary>The prompt in use: Ai/prompts/{PromptVersion}.md. Older versions stay in the folder as history.</summary>
    public const string PromptVersion = "classify-v16";

    /// <summary>v1.52 (phase 1): the prompt while understanding v2 is on (the whole chat, the stance, the other questions), as v1.81.</summary>
    public const string PromptVersionV2 = "classify-v27";

    /// <summary>TASK 20 (v1.84): the prompt while hazem.urf_case_said is on too (the Urfi case as one list).</summary>
    public const string PromptVersionCaseSaid = "classify-v38"; // v1.122: v34 and case_field (v35), an item's meaning is null (v36), the hearings (v37), several (v38)
    public const string StubEnabledKey = "ai.stub_enabled";
    public const string StubBaseUrlKey = "ai.stub_base_url";

    /// <summary>Sent to the test stub instead of any real key (hazem-e2e).</summary>
    public const string StubKey = "e2e-stub-not-a-real-key";

    public static readonly TimeSpan DefaultBudget = TimeSpan.FromSeconds(15);

    /// <summary>TASK 20 (v1.84): 30 seconds while hazem.urf_case_said is on: a hard turn is read instead of falling back.</summary>
    public static readonly TimeSpan CaseSaidBudget = TimeSpan.FromSeconds(30);

    /// <summary>Total time for the call and its one retry (tests shorten it).</summary>
    public TimeSpan Budget { get; init; } = DefaultBudget;

    /// <summary>v1.84: the budget the switch picks; a budget a test set stays as it is.</summary>
    public static TimeSpan BudgetFor(TimeSpan budget, HazemSettings settings) =>
        budget == DefaultBudget && CaseSaidOn(settings) ? CaseSaidBudget : budget;

    /// <summary>v1.84: the Urfi case as one list (understanding v2 and hazem.urf_case_said both on).</summary>
    public static bool CaseSaidOn(HazemSettings settings) =>
        settings.Flag(UnderstandingV2.SwitchKey) && settings.Flag(Office.Application.Urf.UrfCaseSaid.SwitchKey);

    private static readonly Lazy<string> Prompt = new(() => Load(PromptVersion));
    private static readonly Lazy<string> PromptV2 = new(() => Load(PromptVersionV2));
    private static readonly Lazy<string> PromptCaseSaid = new(() => Load(PromptVersionCaseSaid));

    private static string Load(string version)
    {
        using var s = typeof(OpenAiIntentClassifier).Assembly.GetManifestResourceStream($"Office.Infrastructure.Ai.prompts.{version}.md")
            ?? throw new InvalidOperationException($"embedded prompt {version}.md is missing");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>v1.52: the prompt version the switch picks (off: exactly as before).</summary>
    public static string VersionFor(HazemSettings settings) =>
        CaseSaidOn(settings) ? PromptVersionCaseSaid : settings.Flag(UnderstandingV2.SwitchKey) ? PromptVersionV2 : PromptVersion;

    /// <summary>v1.52: the prompt text the switch picks.</summary>
    public static string PromptFor(HazemSettings settings) =>
        CaseSaidOn(settings) ? PromptCaseSaid.Value : settings.Flag(UnderstandingV2.SwitchKey) ? PromptV2.Value : Prompt.Value;

    /// <summary>The schema as v1.81 (the Urfi fields one by one).</summary>
    public static JsonObject Schema { get; } = BuildSchema(caseSaid: false);

    /// <summary>TASK 20 (v1.84): the schema with the Urfi case as one list (case_said) instead of its fields.</summary>
    public static JsonObject SchemaCaseSaid { get; } = BuildSchema(caseSaid: true);

    public static JsonObject SchemaFor(HazemSettings settings) => CaseSaidOn(settings) ? SchemaCaseSaid : Schema;

    /// <summary>v1.58: OpenAI's usage as a priced split (its cached prompt tokens are the cache read; it charges no cache write).</summary>
    public static Office.Application.Costs.TokenUsage? OpenAiTokens(JsonNode? usage)
    {
        var prompt = (int?)usage?["prompt_tokens"];
        var output = (int?)usage?["completion_tokens"];
        if (prompt is null || output is null)
        {
            return null;
        }

        var cached = Math.Min((int?)usage?["prompt_tokens_details"]?["cached_tokens"] ?? 0, prompt.Value);
        return new Office.Application.Costs.TokenUsage(prompt.Value - cached, cached, 0, output.Value);
    }

    /// <summary>The prompt in use, for both providers (v1.26).</summary>
    public static string PromptText => Prompt.Value;

    public async Task<ClassifierOutcome> ClassifyAsync(string text, HazemSettings settings, CancellationToken ct)
    {
        var o = options.Value;
        var (baseUrl, key) = UseStub(settings) ? (settings.Get(StubBaseUrlKey), StubKey) : (o.OpenAiBaseUrl, o.OpenAiApiKey);
        var started = clock.GetTimestamp();
        ClassifierOutcome Done(RawClassification? answer, string? failure, int? input = null, int? output = null) =>
            new(answer, failure, o.OpenAiModel, VersionFor(settings), (int)clock.GetElapsedTime(started).TotalMilliseconds, input, output);

        if (string.IsNullOrWhiteSpace(key))
        {
            return Done(null, ClassifierOutcome.NoKey); // classification switched off: Hazem answers "unclear"
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(BudgetFor(Budget, settings));
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions")
                {
                    Content = JsonContent.Create(Body(o.OpenAiModel, PromptFor(settings), text, SchemaFor(settings))),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await http.SendAsync(request, budget.Token);
                if (IsTransient(response.StatusCode) && attempt == 1)
                {
                    continue; // one retry for a temporary error
                }

                if (!response.IsSuccessStatusCode)
                {
                    return Done(null, ClassifierOutcome.Error);
                }

                var body = await response.Content.ReadFromJsonAsync<JsonNode>(budget.Token);
                var usage = body?["usage"];
                var (answer, failure) = Parse(body?["choices"]?[0]?["message"]?["content"]?.GetValue<string>());
                return Done(answer, failure, (int?)usage?["prompt_tokens"], (int?)usage?["completion_tokens"]) with { Tokens = OpenAiTokens(usage) };
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Done(null, ClassifierOutcome.Timeout);
            }
            catch (HttpRequestException) when (attempt == 1)
            {
                // one retry for a network error
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or FormatException)
            {
                return Done(null, ex is HttpRequestException ? ClassifierOutcome.Error : ClassifierOutcome.InvalidOutput);
            }
        }
    }

    /// <summary>The content must be the schema's object; anything else is invalid output (checked again in Application).</summary>
    public static (RawClassification? Answer, string? Failure) Parse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return (null, ClassifierOutcome.InvalidOutput);
        }

        try
        {
            if (JsonNode.Parse(content) is not JsonObject o
                || o["intent"] is not JsonValue intent || intent.GetValueKind() != JsonValueKind.String
                || o["confidence"] is not JsonValue confidence || confidence.GetValueKind() != JsonValueKind.Number)
            {
                return (null, ClassifierOutcome.InvalidOutput);
            }

            return (new RawClassification(
                intent.GetValue<string>(),
                StringOrNull(o["service"]),
                StringOrNull(o["consultation_mode"]),
                StringOrNull(o["full_name"]),
                confidence.GetValue<double>(),
                StringOrNull(o["matter_type"]),
                StringOrNull(o["matter_subtype"]),
                StringOrNull(o["sender_role"]),
                StringOrNull(o["info_topic"]),
                StringOrNull(o["scope"]),
                StringOrNull(o["courtesy"]),
                StringOrNull(o["name_gender"]),
                // v1.47 (B-32): the choice his words pick, and a day or time he asked for
                o["picked"] is JsonValue p && p.GetValueKind() == JsonValueKind.Number && p.TryGetValue<int>(out var picked) ? picked : null,
                StringOrNull(o["asked_time"]),
                o["time_exact"] is JsonValue e && e.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? e.GetValue<bool>() : null,
                // v1.52 (phase 1): where he stands, and the office's other questions in the same message
                StringOrNull(o["stance"]),
                o["also_asked"] is JsonArray also ? also.Select(StringOrNull).OfType<string>().ToList() : null,
                // v1.60: what he SAID about the Urfi case (hazem.urf_case_said off: the fields one by one, as v1.81)
                StringOrNull(o["urf_wife_past"]),
                StringOrNull(o["urf_guardian"]),
                StringOrNull(o["urf_witnesses"]),
                // v1.72: the ages he said in the chat, and what his words say a file with them is
                IntOrNull(o["urf_husband_age"]),
                IntOrNull(o["urf_wife_age"]),
                StringOrNull(o["file_is"]),
                // v1.76: what an unclear question may mean (2 or 3), so he is asked which one
                o["meanings"] is JsonArray meant ? meant.Select(StringOrNull).OfType<string>().ToList() : null,
                // v1.79: how he wants the call (the latest he said)
                StringOrNull(o["call_app"]),
                // TASK 20 (v1.84): everything he says about his Urfi case, said / asked / taken back, in his order
                CaseSaid(o["case_said"]),
                // v1.90: whether he asks something in this message
                o["asks"] is JsonValue q && q.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? q.GetValue<bool>() : null,
                // v1.122 (B-04.1): the one item of his own case he asks about (court, next_hearing…), else null
                StringOrNull(o["case_field"]),
                // v1.122 (2026-12-17): each hearing he names without its date: from the first, from the last, or back from the one told
                HearingPicks(o["hearing_picks"])), null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return (null, ClassifierOutcome.InvalidOutput);
        }
    }

    /// <summary>The stub is honoured only in the test environment (ENVIRONMENT=test), never in production.</summary>
    private bool UseStub(HazemSettings settings) =>
        settings.Flag(StubEnabledKey) && env.IsEnvironment("test") && settings.Get(StubBaseUrlKey).Length > 0;

    private static bool IsTransient(HttpStatusCode code) =>
        code is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)code >= 500;

    private static string? StringOrNull(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>TASK 20 (v1.84): the items with a known field and kind; anything else is dropped (the code checks every value).</summary>
    private static IReadOnlyList<Office.Application.Urf.UrfSaid>? CaseSaid(JsonNode? n) => n is JsonArray items
        ? items.OfType<JsonObject>()
            .Select(i => (Field: StringOrNull(i["field"]), Kind: StringOrNull(i["kind"]), Item: i))
            .Where(i => i.Field is not null && i.Kind is not null && CaseFields.Contains(i.Field) && CaseKinds.Contains(i.Kind))
            .Select(i => new Office.Application.Urf.UrfSaid(i.Field!, i.Kind!, StringOrNull(i.Item["value"]),
                IntOrNull(i.Item["husband_age"]), IntOrNull(i.Item["wife_age"]), StringOrNull(i.Item["word"]),
                // v1.87: his own words for it; missing is «no words» (never «not checked»), so the item is dropped by the check
                StringOrNull(i.Item["quote"]) ?? ""))
            .ToList()
        : null;

    private static string[] CaseFields => ["wife_past", "guardian", "witnesses", "ages", "has_copy", "agreed", "children"];
    private static string[] CaseKinds => ["said", "asked", "withdrawn", "not_coming"]; // v1.87: not_coming (a guardian who will not come)

    private static int? IntOrNull(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>(out var i) ? i : null;

    private static JsonObject Body(string model, string prompt, string text, JsonObject schema) => new()
    {
        ["model"] = model,
        ["temperature"] = 0,
        ["messages"] = new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = prompt },
            new JsonObject { ["role"] = "user", ["content"] = text }),
        ["response_format"] = new JsonObject
        {
            ["type"] = "json_schema",
            ["json_schema"] = new JsonObject { ["name"] = "hazem_intent", ["strict"] = true, ["schema"] = schema.DeepClone() },
        },
    };

    private static JsonObject BuildSchema(bool caseSaid)
    {
        static JsonArray Codes<T>(bool nullable)
            where T : struct, Enum
        {
            var a = new JsonArray();
            foreach (var v in Enum.GetValues<T>())
            {
                a.Add(Classification.Code(v));
            }

            if (nullable)
            {
                a.Add(null);
            }

            return a;
        }

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("analysis", "subject", "scope", "intent", "service", "consultation_mode", "full_name", "confidence",
                "matter_type", "matter_subtype", "sender_role", "info_topic", "courtesy", "name_gender", "picked", "asked_time", "time_exact",
                "stance", "also_asked", "file_is", "meanings", "call_app", "case_said", "asks", "case_field", "hearing_picks"),
            // v1.24: subject and scope come first, so the model names what the turn is about before it picks an
            // intent. The subject is a few words for that only: it is never read, kept or logged.
            ["properties"] = new JsonObject
            {
                // v1.41 (TASK 17, part B): a short analysis first (what he wants, which service answers it); never read or kept
                ["analysis"] = new JsonObject { ["type"] = "string" },
                ["subject"] = new JsonObject { ["type"] = "string" },
                ["scope"] = new JsonObject { ["type"] = "string", ["enum"] = Codes<Scope>(false) },
                ["intent"] = new JsonObject { ["type"] = "string", ["enum"] = Codes<Intent>(false) },
                ["service"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = Codes<Service>(true) },
                ["consultation_mode"] = new JsonObject { ["type"] = "string", ["enum"] = Codes<ConsultationMode>(false) },
                ["full_name"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                ["matter_type"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = Codes<MatterType>(true) },
                ["matter_subtype"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = Codes<MatterSubtype>(true) },
                ["sender_role"] = new JsonObject { ["type"] = "string", ["enum"] = Codes<SenderRole>(false) },
                ["info_topic"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = Codes<InfoTopic>(true) },
                // v1.32: the greeting's kind, for the approved answer when the code's list does not know the words
                ["courtesy"] = new JsonObject { ["type"] = "string", ["enum"] = Codes<CourtesyKind>(false) },
                // v1.39 (TASK 16): the gender of the name he typed, for «يا أستاذ» / «يا أستاذة» (unknown: «حضرتك»)
                ["name_gender"] = new JsonObject { ["type"] = "string", ["enum"] = Codes<NameGender>(false) },
                ["confidence"] = new JsonObject { ["type"] = "number" },
                // v1.47 (B-32): the waiting choice his words pick (1…n, null for none), and a day or time he asked for
                ["picked"] = new JsonObject { ["type"] = new JsonArray("integer", "null") },
                ["asked_time"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                ["time_exact"] = new JsonObject { ["type"] = "boolean" },
                // v1.52 (phase 1): where he stands (just asking, not wanting it, the price too high…) and up to 3 other office questions
                ["stance"] = new JsonObject { ["type"] = "string", ["enum"] = Codes<Stance>(false) },
                ["also_asked"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string", ["enum"] = Codes<InfoTopic>(false) } },
                // v1.72: what his words say a file sent with them is
                ["file_is"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = new JsonArray("receipt", "other", null) },
                // v1.76: what an unclear question may mean (empty when it is clear)
                ["meanings"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                // v1.79: how he wants the phone or video call (null: not said)
                ["call_app"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = new JsonArray("whatsapp", "facetime", "phone", "meet", null) },
                // TASK 20 (v1.84): what he says about his Urfi case, one item per thing, in his order (empty: nothing)
                ["case_said"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        ["required"] = new JsonArray("field", "kind", "value", "husband_age", "wife_age", "word", "quote"),
                        ["properties"] = new JsonObject
                        {
                            ["field"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(CaseFields.Select(f => (JsonNode?)f).ToArray()) },
                            ["kind"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(CaseKinds.Select(k => (JsonNode?)k).ToArray()) },
                            ["value"] = new JsonObject
                            {
                                ["type"] = new JsonArray("string", "null"),
                                ["enum"] = new JsonArray("first", "divorced", "khul", "widow", "father", "brother", "uncle", "none", "other",
                                    "own", "office", "yes", "no", null),
                            },
                            ["husband_age"] = new JsonObject { ["type"] = new JsonArray("integer", "null") },
                            ["wife_age"] = new JsonObject { ["type"] = new JsonArray("integer", "null") },
                            ["word"] = new JsonObject { ["type"] = new JsonArray("string", "null") },
                            // v1.87: the client's own words that say it (checked against his messages)
                            ["quote"] = new JsonObject { ["type"] = "string" },
                        },
                    },
                },
                // v1.90: whether this message asks something (a question nothing else answers gets «later», never «again»)
                ["asks"] = new JsonObject { ["type"] = "boolean" },
                // v1.122 (B-04.1): the one item of his own case he asks about, answered from his cases just told
                ["case_field"] = new JsonObject
                {
                    ["type"] = new JsonArray("string", "null"),
                    ["enum"] = new JsonArray("court", "case_number", "next_hearing", "requirements", "last_decision", "one_hearing",
                        "all_hearings", null),
                },
                // v1.122 (the owner, 2026-12-17: «اول جلسه خالص… بعدها اخر جلسه»): each hearing he names by its place, in his order:
                // order from the first («أول جلسة» = 1), from_end from the last («آخر جلسة» = 1), back before the one he was told last
                // («اللي قبلها» = 1), only one of them each; null when he names none by its place (a date is read by the code)
                ["hearing_picks"] = new JsonObject
                {
                    ["type"] = new JsonArray("array", "null"),
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        ["required"] = new JsonArray("order", "from_end", "back"),
                        ["properties"] = new JsonObject
                        {
                            ["order"] = new JsonObject { ["type"] = new JsonArray("integer", "null") },
                            ["from_end"] = new JsonObject { ["type"] = new JsonArray("integer", "null") },
                            ["back"] = new JsonObject { ["type"] = new JsonArray("integer", "null") },
                        },
                    },
                },
            },
        };
        return caseSaid ? schema : AsV181(schema);
    }

    /// <summary>
    /// v1.84: the schema exactly as v1.81 (hazem.urf_case_said off): the Urfi fields one by one, after also_asked, in v1.81's order,
    /// and no case_said.
    /// </summary>
    /// <summary>The fields only the schema with hazem.urf_case_said on has (v1.84 case_said, v1.90 asks).</summary>
    /// <summary>v1.122: the hearings he names by their place (at most 5 kept; each with one count of 1 or more).</summary>
    private static IReadOnlyList<HearingPick>? HearingPicks(JsonNode? node) =>
        node is JsonArray a
            ? [.. a.OfType<JsonObject>().Select(p => new HearingPick(IntOrNull(p["order"]), IntOrNull(p["from_end"]), IntOrNull(p["back"])))
                .Where(p => p.Order is >= 1 || p.FromEnd is >= 1 || p.Back is >= 1).Take(5)]
            : null;

    private static string[] CaseSaidOnly => ["case_said", "asks", "case_field", "hearing_picks"]; // v1.122: case_field // a property: Schema is built before the static fields below it

    private static JsonObject AsV181(JsonObject schema)
    {
        var urf = new (string Name, JsonObject Field)[]
        {
            ("urf_wife_past", new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = new JsonArray("first", "divorced", "khul", "widow", null) }),
            ("urf_guardian", new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = new JsonArray("father", "brother", "uncle", "none", null) }),
            ("urf_witnesses", new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = new JsonArray("office", "own", null) }),
            ("urf_husband_age", new JsonObject { ["type"] = new JsonArray("integer", "null") }),
            ("urf_wife_age", new JsonObject { ["type"] = new JsonArray("integer", "null") }),
        };
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (name, field) in ((JsonObject)schema["properties"]!).Where(p => !CaseSaidOnly.Contains(p.Key)).ToList())
        {
            properties[name] = field!.DeepClone();
            if (name == "also_asked")
            {
                foreach (var (n, f) in urf)
                {
                    properties[n] = f;
                }
            }
        }

        foreach (var name in ((JsonArray)schema["required"]!).Select(n => (string)n!).Where(n => !CaseSaidOnly.Contains(n)))
        {
            required.Add(name);
            if (name == "also_asked")
            {
                foreach (var (n, _) in urf)
                {
                    required.Add(n);
                }
            }
        }

        return new JsonObject
        {
            ["type"] = schema["type"]!.DeepClone(),
            ["additionalProperties"] = false,
            ["required"] = required,
            ["properties"] = properties,
        };
    }
}
