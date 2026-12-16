using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Office.Application.Responders;
using Office.Application.Texts;
using Office.Application.Turns;
using Office.Application.Understanding;
using Office.Infrastructure;
using Office.Infrastructure.Ai;

namespace Office.UnitTests;

/// <summary>T-07/T-09: what reaches the AI, the closed lists, the fallback, and the OpenAI call itself (faked).</summary>
public sealed class UnderstandingTests
{
    private static readonly HazemSettings Settings = new(new Dictionary<string, string>());

    private static Turn TurnOf(params IncomingMessage[] m) => new("wt:u", "201000000041", null, m);

    private static IncomingMessage Text(string t) => new("wamid.t", MessageType.Text, t, null, null);

    // ---------- the text the AI sees ----------

    [Fact]
    public void No_media_field_ever_reaches_the_ai_text()
    {
        var image = new IncomingMessage("wamid.i", MessageType.Image, null, null, null, Caption: "دي البطاقة",
            Media: new MediaRef(MediaStatus.Stored, "office-sensitive", "wa/2026/10/KEY-SECRET.jpg", "image/jpeg", 1234, "SHA-SECRET", "FILENAME-SECRET.jpg"));
        var voice = new IncomingMessage("wamid.v", MessageType.Audio, null, null, null,
            Media: new MediaRef(MediaStatus.Stored, "office-media", "wa/2026/10/VOICE-KEY.ogg", "audio/ogg"),
            Transcript: new Transcript(Transcript.Done, "عايز أحجز", "ar"));
        var location = new IncomingMessage("wamid.l", MessageType.Location, null, null, null, Location: new Location(30.1m, 31.2m, "LOCATION-SECRET"));

        var text = AiInput.Build(TurnOf(Text("السلام عليكم"), image, voice, location))!;

        Assert.Equal("السلام عليكم\nدي البطاقة\nعايز أحجز", text);
        foreach (var leak in new[] { "office-", "KEY-SECRET", "SHA-SECRET", "FILENAME-SECRET", "image/jpeg", "audio/ogg", "VOICE-KEY", "LOCATION-SECRET", "30.1", "wa/2026" })
        {
            Assert.DoesNotContain(leak, text);
        }
    }

    [Fact]
    public void A_photo_without_words_never_reaches_the_ai() =>
        Assert.Null(AiInput.Build(TurnOf(new IncomingMessage("wamid.i", MessageType.Image, null, null, null,
            Media: new MediaRef(MediaStatus.Stored, "office-sensitive", "wa/2026/10/a.jpg")))));

    [Fact]
    public void A_failed_transcript_is_not_sent() =>
        Assert.Null(AiInput.Build(TurnOf(new IncomingMessage("wamid.v", MessageType.Audio, null, null, null,
            Media: new MediaRef(MediaStatus.Stored), Transcript: new Transcript(Transcript.Failed, "partial words", "ar")))));

    [Theory]
    [InlineData("كلمني على 01012345678 بكرة", "كلمني على [رقم] بكرة")]
    [InlineData("رقمي ٠١٠١٢٣٤٥٦٧٨", "رقمي [رقم]")]
    [InlineData("رقمي +20 101 234 5678", "رقمي [رقم]")]
    [InlineData("الرقم القومي 29801011234567", "الرقم القومي [رقم_قومي]")]
    [InlineData("ابعت على a.b@example.com", "ابعت على [ايميل]")]
    [InlineData("عندي 3 قضايا من 2019", "عندي 3 قضايا من 2019")]
    [InlineData("الجلسة 12-10-2026 ورقمي 010-1234-5678", "الجلسة 12-10-2026 ورقمي [رقم]")]
    [InlineData("الجلسة ٢٠٢٦-١٠-١٢", "الجلسة ٢٠٢٦-١٠-١٢")]
    public void Phones_ids_and_emails_are_replaced_before_the_ai(string input, string expected) =>
        Assert.Equal(expected, AiInput.Redact(input));

    // ---------- closed lists and fallback ----------

    private static ClassifierOutcome Answer(string intent, double confidence = 0.9, string? service = null, string? mode = "unknown", string? name = null) =>
        new(new RawClassification(intent, service, mode, name, confidence), null, "m", "classify-v1", 10);

    [Fact]
    public void A_valid_answer_is_kept()
    {
        var c = Classification.From(Answer("service_by_name", service: "document_review", mode: "office"), Settings);
        Assert.False(c.IsFallback);
        Assert.Equal(Intent.ServiceByName, c.Intent);
        Assert.Equal(Service.DocumentReview, c.Service);
        Assert.Equal(ConsultationMode.Office, c.Mode);
    }

    [Theory]
    [InlineData("book_now", null, 0.9, Classification.UnknownValue)]      // intent outside the list
    [InlineData("ServiceByName", null, 0.9, Classification.UnknownValue)] // not the exact code
    [InlineData("service_by_name", "divorce_lawsuit", 0.9, Classification.UnknownValue)]
    [InlineData("consultation_request", null, 1.5, Classification.UnknownValue)]
    [InlineData("consultation_request", null, 0.59, Classification.LowConfidence)]
    public void Anything_outside_the_lists_or_unsure_becomes_other(string intent, string? service, double confidence, string reason)
    {
        var c = Classification.From(Answer(intent, confidence, service), Settings);
        Assert.Equal(Intent.Other, c.Intent);
        Assert.Equal(reason, c.FallbackReason);
    }

    [Theory]
    [InlineData(ClassifierOutcome.NoKey)]
    [InlineData(ClassifierOutcome.Timeout)]
    [InlineData(ClassifierOutcome.Error)]
    [InlineData(ClassifierOutcome.InvalidOutput)]
    public void A_failed_call_becomes_other_with_its_reason(string reason)
    {
        var c = Classification.From(new ClassifierOutcome(null, reason, "m", "classify-v1", 5), Settings);
        Assert.Equal(Intent.Other, c.Intent);
        Assert.Equal(reason, c.FallbackReason);
    }

    [Fact]
    public void Min_confidence_comes_from_the_settings() =>
        Assert.False(Classification.From(Answer("greeting", 0.5), new HazemSettings(new Dictionary<string, string> { [Classification.MinConfidenceKey] = "0.4" })).IsFallback);

    // ---------- v1.24: the scope guard ----------

    private static ClassifierOutcome Scoped(string intent, string? scope, string? service = null) =>
        new(new RawClassification(intent, service, "unknown", null, 0.9, Scope: scope), null, "m", "classify-v10", 10);

    [Theory]
    [InlineData("consultation_request", null)]
    [InlineData("service_by_name", "case_representation")]
    [InlineData("price_question", "consultation_phone_video")]
    [InlineData("office_info", null)] // no topic: off_topic, not the unclear answer
    public void A_subject_outside_law_and_the_office_is_off_topic_whatever_the_intent(string intent, string? service)
    {
        var c = Classification.From(Scoped(intent, "outside", service), Settings);
        Assert.False(c.IsFallback);
        Assert.Equal((Intent.OffTopic, (Service?)null, Scope.Outside), (c.Intent, c.Service, c.Scope));
    }

    [Theory]
    [InlineData("press")]
    [InlineData("vendor")]
    [InlineData("lawyer_colleague")]
    public void Someone_writing_to_the_office_is_never_turned_away_by_the_guard(string role)
    {
        var raw = new RawClassification("other", null, "unknown", null, 0.9, SenderRole: role, Scope: "outside");
        Assert.Equal(Intent.Other, Classification.From(new(raw, null, "m", "classify-v10", 10), Settings).Intent);
    }

    [Fact]
    public void Abuse_outside_the_office_keeps_its_warning() =>
        Assert.Equal(Intent.Abusive, Classification.From(Scoped("abusive", "outside"), Settings).Intent);

    [Theory]
    [InlineData("office")]
    [InlineData(null)]       // an older stub or a missing field
    [InlineData("medical")]  // outside the list: never a reason to refuse a client
    public void Anything_but_outside_keeps_the_intent(string? scope)
    {
        var c = Classification.From(Scoped("consultation_request", scope), Settings);
        Assert.Equal((Intent.ConsultationRequest, Scope.Office), (c.Intent, c.Scope));
    }

    [Fact]
    public void The_schema_asks_for_the_analysis_the_subject_and_the_scope_before_the_intent()
    {
        var properties = OpenAiIntentClassifier.Schema["properties"]!.AsObject();
        Assert.Equal(["analysis", "subject", "scope", "intent"], properties.Take(4).Select(p => p.Key)); // v1.41: the analysis first
        Assert.Equal(["office", "outside"], properties["scope"]!["enum"]!.AsArray().Select(n => (string?)n));
        Assert.Contains("scope", OpenAiIntentClassifier.Schema["required"]!.AsArray().Select(n => (string?)n));
    }

    // ---------- v1.26: two providers ----------

    private sealed class Canned(params ClassifierOutcome[] outcomes) : IIntentClassifier
    {
        public int Calls { get; private set; }

        public Task<ClassifierOutcome> ClassifyAsync(string text, HazemSettings settings, CancellationToken ct) =>
            Task.FromResult(outcomes[Math.Min(Calls++, outcomes.Length - 1)]);
    }

    private static ClassifierOutcome Failed(string reason, string model) => new(null, reason, model, "classify-v10", 300);

    private static ClassifierOutcome Answered(string model) =>
        new(new RawClassification("greeting", null, "unknown", null, 0.9), null, model, "classify-v10", 200);

    [Theory]
    [InlineData(null, "gpt")]          // the default
    [InlineData("openai", "gpt")]
    [InlineData("anthropic", "claude")]
    public async Task Ai_provider_picks_who_answers_first(string? provider, string model)
    {
        var (openAi, anthropic) = (new Canned(Answered("gpt")), new Canned(Answered("claude")));
        var settings = new HazemSettings(provider is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [RoutingIntentClassifier.ProviderKey] = provider });
        var outcome = await new RoutingIntentClassifier(openAi, anthropic).ClassifyAsync("أهلا", settings, CancellationToken.None);
        Assert.Equal(model, outcome.Model);
        Assert.Equal(1, openAi.Calls + anthropic.Calls); // the other one is not asked
    }

    [Theory]
    [InlineData(ClassifierOutcome.NoKey)]
    [InlineData(ClassifierOutcome.Error)]          // no credits left, a 5xx
    [InlineData(ClassifierOutcome.InvalidOutput)]
    public async Task When_the_first_fails_the_other_answers_in_the_same_turn(string reason)
    {
        var (openAi, anthropic) = (new Canned(Failed(reason, "gpt")), new Canned(Answered("claude")));
        var outcome = await new RoutingIntentClassifier(openAi, anthropic).ClassifyAsync("أهلا", Settings, CancellationToken.None);
        Assert.Equal(("claude", 500), (outcome.Model, outcome.LatencyMs)); // both calls' time
    }

    [Fact]
    public async Task A_timeout_is_not_asked_twice_and_two_failures_keep_the_first_reason()
    {
        var (openAi, anthropic) = (new Canned(Failed(ClassifierOutcome.Timeout, "gpt")), new Canned(Answered("claude")));
        Assert.Equal(ClassifierOutcome.Timeout,
            (await new RoutingIntentClassifier(openAi, anthropic).ClassifyAsync("أهلا", Settings, CancellationToken.None)).FailureReason);
        Assert.Equal(0, anthropic.Calls);

        var both = new RoutingIntentClassifier(new Canned(Failed(ClassifierOutcome.Error, "gpt")), new Canned(Failed(ClassifierOutcome.NoKey, "claude")));
        Assert.Equal(ClassifierOutcome.Error, (await both.ClassifyAsync("أهلا", Settings, CancellationToken.None)).FailureReason);
    }

    [Fact]
    public void Anthropic_gets_every_nullable_list_as_any_of_string_or_null()
    {
        var schema = AnthropicIntentClassifier.BuildSchema();
        var service = schema["properties"].GetProperty("service").GetProperty("anyOf");
        Assert.Equal(Enum.GetValues<Service>().Select(Classification.Code), service[0].GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("null", service[1].GetProperty("type").GetString());
        Assert.Equal("string", schema["properties"].GetProperty("full_name").GetProperty("anyOf")[0].GetProperty("type").GetString());
        Assert.Equal("string", schema["properties"].GetProperty("intent").GetProperty("type").GetString()); // not nullable: as it was
        // v1.73: a nullable integer stays an integer (the choice picked, the ages came back as text and were read as nothing)
        foreach (var name in new[] { "picked", "urf_husband_age", "urf_wife_age" })
        {
            Assert.Equal("integer", schema["properties"].GetProperty(name).GetProperty("anyOf")[0].GetProperty("type").GetString());
        }

        Assert.False(schema["properties"].TryGetProperty("case_said", out _)); // v1.84: off is v1.81's schema

        // v1.84 (TASK 20): with the switch on, inside case_said's items too (the ages stay integers; the value keeps its list)
        var on = AnthropicIntentClassifier.BuildSchema(caseSaid: true);
        Assert.False(on["properties"].TryGetProperty("urf_guardian", out _));
        var item = on["properties"].GetProperty("case_said").GetProperty("items").GetProperty("properties");
        foreach (var name in new[] { "husband_age", "wife_age" })
        {
            Assert.Equal("integer", item.GetProperty(name).GetProperty("anyOf")[0].GetProperty("type").GetString());
        }

        Assert.Contains("father", item.GetProperty("value").GetProperty("anyOf")[0].GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("string", item.GetProperty("field").GetProperty("type").GetString());
    }

    [Fact]
    public void The_switch_off_is_v1_81s_prompt_schema_and_budget_and_on_is_the_list()
    {
        var off = new HazemSettings(new Dictionary<string, string> { [UnderstandingV2.SwitchKey] = "true" });
        var on = new HazemSettings(new Dictionary<string, string>
        {
            [UnderstandingV2.SwitchKey] = "true", [Office.Application.Urf.UrfCaseSaid.SwitchKey] = "true",
        });
        Assert.Equal("classify-v27", OpenAiIntentClassifier.VersionFor(off));
        Assert.Equal("classify-v38", OpenAiIntentClassifier.VersionFor(on)); // v1.122: v34 and case_field (v35, v36), the hearings (v37), several (v38)
        Assert.Contains("case_field", ((System.Text.Json.Nodes.JsonArray)OpenAiIntentClassifier.SchemaFor(on)["required"]!).Select(n => (string)n!));
        Assert.DoesNotContain("case_field", ((System.Text.Json.Nodes.JsonArray)OpenAiIntentClassifier.SchemaFor(off)["required"]!).Select(n => (string)n!));
        Assert.Contains("hearing_picks", ((System.Text.Json.Nodes.JsonArray)OpenAiIntentClassifier.SchemaFor(on)["required"]!).Select(n => (string)n!));
        Assert.DoesNotContain("hearing_picks", ((System.Text.Json.Nodes.JsonArray)OpenAiIntentClassifier.SchemaFor(off)["required"]!).Select(n => (string)n!));
        Assert.Equal(TimeSpan.FromSeconds(15), OpenAiIntentClassifier.BudgetFor(OpenAiIntentClassifier.DefaultBudget, off));
        Assert.Equal(TimeSpan.FromSeconds(30), OpenAiIntentClassifier.BudgetFor(OpenAiIntentClassifier.DefaultBudget, on));
        Assert.Contains("urf_guardian", ((System.Text.Json.Nodes.JsonArray)OpenAiIntentClassifier.SchemaFor(off)["required"]!).Select(n => (string)n!));
        Assert.Contains("case_said", ((System.Text.Json.Nodes.JsonArray)OpenAiIntentClassifier.SchemaFor(on)["required"]!).Select(n => (string)n!));
        Assert.Contains("asks", ((System.Text.Json.Nodes.JsonArray)OpenAiIntentClassifier.SchemaFor(on)["required"]!).Select(n => (string)n!)); // v1.90
        Assert.DoesNotContain("asks", ((System.Text.Json.Nodes.JsonArray)OpenAiIntentClassifier.SchemaFor(off)["required"]!).Select(n => (string)n!));
        // understanding v2 off: the switch alone changes nothing
        var alone = new HazemSettings(new Dictionary<string, string> { [Office.Application.Urf.UrfCaseSaid.SwitchKey] = "true" });
        Assert.Equal(OpenAiIntentClassifier.PromptVersion, OpenAiIntentClassifier.VersionFor(alone));
    }

    [Fact]
    public void The_v1_81_schema_is_the_one_it_was()
    {
        var names = ((System.Text.Json.Nodes.JsonObject)OpenAiIntentClassifier.Schema["properties"]!).Select(p => p.Key).ToList();
        Assert.Equal(["analysis", "subject", "scope", "intent", "service", "consultation_mode", "full_name", "matter_type", "matter_subtype",
            "sender_role", "info_topic", "courtesy", "name_gender", "confidence", "picked", "asked_time", "time_exact", "stance", "also_asked",
            "urf_wife_past", "urf_guardian", "urf_witnesses", "urf_husband_age", "urf_wife_age", "file_is", "meanings", "call_app"], names);
    }

    [Fact]
    public void The_case_items_are_read_and_anything_unknown_is_dropped()
    {
        var json = """
            {"intent":"other","confidence":0.8,"case_said":[
              {"field":"guardian","kind":"withdrawn","value":"brother","husband_age":null,"wife_age":null,"word":null},
              {"field":"guardian","kind":"asked","value":"father","husband_age":null,"wife_age":null,"word":null},
              {"field":"ages","kind":"said","value":null,"husband_age":30,"wife_age":25,"word":null},
              {"field":"price","kind":"said","value":"x","husband_age":null,"wife_age":null,"word":null},
              {"field":"witnesses","kind":"maybe","value":"own","husband_age":null,"wife_age":null,"word":null}]}
            """;
        var (raw, failure) = OpenAiIntentClassifier.Parse(json);
        Assert.Null(failure);
        Assert.Equal(3, raw!.CaseSaid!.Count);
        var facts = Office.Application.Urf.UrfFacts.Of(raw.CaseSaid);
        Assert.Equal(("father", (string?)null, 30, 25), (facts.Asked?.Value, facts.Guardian, facts.HusbandAge, facts.WifeAge));
        Assert.Equal([Office.Application.Urf.UrfStep.Guardian], facts.Withdrawn); // v1.87: the brother taken back AND the father asked: both kept
    }

    [Fact]
    public void V122_the_hearings_he_names_by_their_place_in_his_order() // the owner, 2026-12-17: «اول جلسه خالص… بعدها اخر جلسه»
    {
        var (raw, failure) = OpenAiIntentClassifier.Parse("""
            {"intent":"existing_matter","confidence":0.9,"case_field":"one_hearing","hearing_picks":[
              {"order":1,"from_end":null,"back":null},{"order":null,"from_end":1,"back":null},{"order":null,"from_end":null,"back":null}]}
            """);
        Assert.Null(failure);
        Assert.Equal([new Office.Application.CaseStatus.HearingPick(1, null, null), new Office.Application.CaseStatus.HearingPick(null, 1, null)],
            raw!.HearingPicks!); // a pick with no count is dropped
        Assert.Null(OpenAiIntentClassifier.Parse("""{"intent":"other","confidence":0.9,"hearing_picks":null}""").Answer!.HearingPicks);
    }

    [Fact]
    public async Task Anthropic_without_a_key_makes_no_call()
    {
        var anthropic = new AnthropicIntentClassifier(Options.Create(new HazemOptions()), TimeProvider.System);
        Assert.Equal(ClassifierOutcome.NoKey, (await anthropic.ClassifyAsync("أهلا", Settings, CancellationToken.None)).FailureReason);
    }

    // ---------- the OpenAI call (faked HTTP) ----------

    private sealed class FakeOpenAi(Func<int, HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<(string Url, string? Auth, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), await request.Content!.ReadAsStringAsync(ct)));
            return await answer(Calls.Count, request);
        }
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static HttpResponseMessage Ok(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(new JsonObject
        {
            ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = content } }),
            ["usage"] = new JsonObject { ["prompt_tokens"] = 321, ["completion_tokens"] = 12 },
        }.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    private const string GoodContent = """{"intent":"legal_question","service":null,"consultation_mode":"unknown","full_name":null,"confidence":0.93}""";

    private static (OpenAiIntentClassifier Classifier, FakeOpenAi Http) Make(Func<int, HttpRequestMessage, Task<HttpResponseMessage>> answer,
        string key = "sk-REAL-KEY-SECRET", string env = "test", TimeSpan? budget = null)
    {
        var http = new FakeOpenAi(answer);
        var options = Options.Create(new HazemOptions { OpenAiApiKey = key });
        return (new OpenAiIntentClassifier(new HttpClient(http), options, new Env(env), TimeProvider.System)
        {
            Budget = budget ?? OpenAiIntentClassifier.DefaultBudget,
        }, http);
    }

    [Fact]
    public async Task Structured_output_request_with_temperature_0_and_the_prompt_version()
    {
        var (classifier, http) = Make((_, _) => Task.FromResult(Ok(GoodContent)));
        var outcome = await classifier.ClassifyAsync("ينفع أطلق؟", Settings, CancellationToken.None);

        Assert.Equal("legal_question", outcome.Answer?.Intent);
        Assert.Equal((321, 12, OpenAiIntentClassifier.PromptVersion), (outcome.InputTokens!.Value, outcome.OutputTokens!.Value, outcome.PromptVersion));
        var body = JsonNode.Parse(Assert.Single(http.Calls).Body)!;
        Assert.Equal(0, (int)body["temperature"]!);
        Assert.Equal("json_schema", (string?)body["response_format"]!["type"]);
        Assert.True((bool)body["response_format"]!["json_schema"]!["strict"]!);
        Assert.Equal("https://api.openai.com/v1/chat/completions", http.Calls[0].Url);
    }

    [Fact]
    public void The_schema_lists_exactly_the_closed_intents()
    {
        var intents = OpenAiIntentClassifier.Schema["properties"]!["intent"]!["enum"]!.AsArray().Select(n => (string?)n).ToList();
        Assert.Equal(Enum.GetValues<Intent>().Select(Classification.Code), intents);
        Assert.False((bool)OpenAiIntentClassifier.Schema["additionalProperties"]!);
    }

    [Fact]
    public async Task Empty_key_means_no_call_at_all()
    {
        var (classifier, http) = Make((_, _) => Task.FromResult(Ok(GoodContent)), key: "");
        Assert.Equal(ClassifierOutcome.NoKey, (await classifier.ClassifyAsync("x", Settings, CancellationToken.None)).FailureReason);
        Assert.Empty(http.Calls);
    }

    [Fact]
    public async Task One_retry_for_a_temporary_error_then_it_gives_up()
    {
        var (once, h1) = Make((n, _) => Task.FromResult(n == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Ok(GoodContent)));
        Assert.Equal("legal_question", (await once.ClassifyAsync("x", Settings, CancellationToken.None)).Answer?.Intent);
        Assert.Equal(2, h1.Calls.Count);

        var (always, h2) = Make((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        Assert.Equal(ClassifierOutcome.Error, (await always.ClassifyAsync("x", Settings, CancellationToken.None)).FailureReason);
        Assert.Equal(2, h2.Calls.Count);
    }

    [Fact]
    public async Task A_slow_answer_is_a_timeout()
    {
        var (classifier, _) = Make(async (_, r) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None);
            return Ok(GoodContent);
        }, budget: TimeSpan.FromMilliseconds(200));
        Assert.Equal(ClassifierOutcome.Timeout, (await classifier.ClassifyAsync("x", Settings, CancellationToken.None)).FailureReason);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"intent":5,"confidence":0.9}""")]
    [InlineData("""{"service":null}""")]
    [InlineData("")]
    public async Task Output_that_is_not_the_schema_is_invalid(string content)
    {
        var (classifier, _) = Make((_, _) => Task.FromResult(Ok(content)));
        Assert.Equal(ClassifierOutcome.InvalidOutput, (await classifier.ClassifyAsync("x", Settings, CancellationToken.None)).FailureReason);
    }

    private static readonly HazemSettings Stub = new(new Dictionary<string, string>
    {
        [OpenAiIntentClassifier.StubEnabledKey] = "true",
        [OpenAiIntentClassifier.StubBaseUrlKey] = "http://meta-stub:8080/v1",
    });

    [Fact]
    public async Task The_stub_gets_a_dummy_key_never_the_real_one()
    {
        var (classifier, http) = Make((_, _) => Task.FromResult(Ok(GoodContent)));
        await classifier.ClassifyAsync("x", Stub, CancellationToken.None);
        Assert.Equal("http://meta-stub:8080/v1/chat/completions", http.Calls[0].Url);
        Assert.Equal("Bearer " + OpenAiIntentClassifier.StubKey, http.Calls[0].Auth);
        Assert.DoesNotContain("REAL-KEY", string.Join("|", http.Calls));
    }

    [Fact]
    public async Task The_stub_setting_is_ignored_outside_the_test_environment()
    {
        var (classifier, http) = Make((_, _) => Task.FromResult(Ok(GoodContent)), env: "production");
        await classifier.ClassifyAsync("x", Stub, CancellationToken.None);
        Assert.StartsWith("https://api.openai.com/v1", http.Calls[0].Url);
    }
}

/// <summary>Approved texts: slots, part-5 placeholders, B-21 splitting, fallback and inactive texts.</summary>
public sealed class ApprovedTextTests
{
    private static ApprovedText T(string key, string text, bool active = true, int max = 300) => new(key, 1, text, max, active);

    [Fact]
    public void System_slots_are_filled_and_missing_office_values_block_the_text()
    {
        Assert.Equal("استلمت الصورة ✅", TextRenderer.Render(T("m", "استلمت {{media}} ✅"), new Dictionary<string, string> { ["media"] = "الصورة" }).Text);
        Assert.Equal(TextRenderer.MissingValue, TextRenderer.Render(T("a", "العنوان: {{OFFICE_ADDRESS}}"), null).Reason);
        Assert.Equal(TextRenderer.MissingValue, TextRenderer.Render(T("b", "وهيرد عليك [المسؤول]."), null).Reason);
        Assert.Equal(TextRenderer.MissingValue, TextRenderer.Render(T("c", "استلمت {{media}}"), null).Reason);
    }

    [Fact]
    public void A_long_text_is_split_at_the_end_of_a_sentence()
    {
        var first = new string('أ', 200) + ".";
        var second = new string('ب', 150) + ".";
        var parts = TextRenderer.Split(first + " " + second, 300);
        Assert.Equal([first, second], parts);
        Assert.All(TextRenderer.Split(string.Join(' ', Enumerable.Repeat("كلمة", 200)), 300), p => Assert.True(p.Length <= 300));
    }

    [Fact]
    public void Inactive_text_is_never_sent_and_the_fallback_goes_instead_with_the_reason()
    {
        var texts = new Dictionary<string, ApprovedText>
        {
            ["unclear"] = T("unclear", "مش واضح", active: false),
            ["offer"] = T("offer", "عرض"),
        }.Where(kv => kv.Value.Active).ToDictionary();
        var c = ReplyComposer.Compose("wt:1", "wamid.1", [new ReplyStep("unclear", "offer")], texts);

        var a = Assert.Single(c.Actions);
        Assert.Equal("عرض", a.Text);
        Assert.Equal(("hazem:wt:1:0", "wamid.1"), (a.IdempotencyKey, a.ContextWamid));
        var r = Assert.Single(c.Records);
        Assert.Equal(("offer", 1, "unclear", TextRenderer.Inactive), (r.Key, r.Version, r.InsteadOf, r.Reason));
    }

    [Fact]
    public void Without_a_fallback_nothing_is_sent_and_the_reason_is_kept()
    {
        var c = ReplyComposer.Compose("wt:1", null, [new ReplyStep("thanks")], new Dictionary<string, ApprovedText>());
        Assert.Empty(c.Actions);
        Assert.Equal(new SkippedText("thanks", TextRenderer.Inactive), Assert.Single(c.Skipped));
    }

    [Fact]
    public void The_same_text_is_never_sent_twice_in_one_answer()
    {
        var texts = new Dictionary<string, ApprovedText> { ["offer"] = T("offer", "عرض") };
        var c = ReplyComposer.Compose("wt:1", null, [new ReplyStep("price", "offer"), new ReplyStep("offer")], texts);
        Assert.Single(c.Actions);
    }
}
