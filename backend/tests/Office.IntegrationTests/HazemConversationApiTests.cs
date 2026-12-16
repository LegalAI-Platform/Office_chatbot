using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Office.Infrastructure.Ai;

namespace Office.IntegrationTests;

/// <summary>
/// TASK 04 through the real API and database: responder hazem, OpenAI faked at the HTTP boundary.
/// Same collection as HazemApiTests: they share the settings table, so they never run at once.
/// </summary>
[Collection(nameof(HazemApiTests))]
public sealed class HazemConversationApiTests(TestDatabase db) : IAsyncLifetime
{
    private const string Client = "201000000071";
    // v1.32 (B-01.1): the welcome with its two buttons, no name question (0034); v1.93: without «المساعد الرقمي» (0071)
    private const string Welcome = "أنا حازم من مكتب المستشار سعد فتحي سعد للمحاماة.\nحضرتك تحب تعرف خدمات المكتب، ولا تحكيلي محتاج إيه وأساعدك؟";
    private const string Offer = "المستشار يقدر يشوف الموضوع مع حضرتك في استشارة: بالتليفون بـ500 أو في المكتب بـ1,000.";
    private const string AskTopic = "ولو تحب، قولّي باختصار الموضوع عن إيه عشان المستشار يبقى عارفه.";
    private ApiFactory _factory = null!;
    private HttpClient _n8n = null!;
    private int _n;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await db.ExecAsync("""
            TRUNCATE hazem.turns, hazem.ai_usage, hazem.generated_replies, hazem.send_results, hazem.turn_replies, hazem.classifications, hazem.panel_alerts, hazem.panel_alert_reads, hazem.staff_tasks, hazem.staff_task_turns, hazem.list_entries;
            TRUNCATE hazem.panel_audit; DELETE FROM hazem.panel_users; -- they point at hazem.staff
            DELETE FROM hazem.staff;
            DELETE FROM hazem.intakes; DELETE FROM hazem.conversations; DELETE FROM hazem.persons;
            """);
        await db.SetAsync("responder", "hazem");
        await db.SetAsync("hazem.recipients", Client);
        await db.SetAsync("hazem.open_to_all", "false");
        _factory = new ApiFactory(db);
        _n8n = _factory.CreateN8nClient();
    }

    public async ValueTask DisposeAsync()
    {
        _n8n.Dispose();
        await _factory.DisposeAsync();
        await db.SetAsync("responder", "hazem");
        await db.SetAsync("hazem.recipients", "");
    }

    /// <summary>The API with its clock stopped at one instant, for a test whose answer depends on the hour (v1.115, B-06).</summary>
    private async Task At(DateTimeOffset now)
    {
        _n8n.Dispose();
        await _factory.DisposeAsync();
        _factory = new ApiFactory(db, new FixedClock(now));
        _n8n = _factory.CreateN8nClient();
    }

    private async Task<JsonNode> Post(JsonArray messages, string waId = Client)
    {
        var r = await _n8n.PostAsJsonAsync("/api/hazem/turns", new JsonObject
        {
            ["turn_id"] = $"wt:00000000-0000-0000-0004-{++_n:D12}",
            ["wa_id"] = waId,
            ["contact_name"] = "CONTACT-SECRET",
            ["messages"] = messages,
        }, Ct);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
    }

    private Task<JsonNode> Say(string text, string waId = Client) => Post(new JsonArray(new JsonObject
    {
        ["wamid"] = $"wamid.T04-{_n + 1}", ["type"] = "text", ["text"] = text, ["sent_at"] = "2026-10-22T12:00:00+03:00", ["context_wamid"] = null,
    }), waId);

    private static List<string?> Texts(JsonNode response) => response["actions"]!.AsArray().Select(a => (string?)a!["text"]).ToList();

    [Fact]
    public async Task A_booking_request_in_the_first_message_gets_the_offer_at_once_and_a_later_name_is_kept()
    {
        // v1.21 (B-01.6): the salam is returned first; v1.32: then the request is answered at once (no welcome, no name).
        Assert.Equal(["وعليكم السلام ورحمة الله وبركاته", Offer, AskTopic], // B-25: the topic is still unknown
            Texts(await Say("السلام عليكم عايز أحجز استشارة")));
        Assert.Equal(["أهلًا بحضرتك 👋 تحت أمرك، محتاج إيه؟"], Texts(await Say("محمد أحمد علي حسن"))); // a name on its own: kept, a short reply

        Assert.Equal("محمد أحمد علي حسن|true|bot_active|offer_sent|new_client|", await db.ScalarAsync<string>($"""
            SELECT p.name_normalized || '|' || p.full_name_provided || '|' || c.state || '|' || i.state || '|' || i.client_type || '|' || COALESCE(i.pending_intent, '')
              FROM hazem.persons p JOIN hazem.conversations c ON c.person_id = p.id JOIN hazem.intakes i ON i.person_id = p.id
             WHERE p.wa_id = '{Client}'
            """));
        Assert.Equal("greet_salam:1,consultation_offer:3,ask_topic:2,greeting:1", await db.ScalarAsync<string>( // 0034: «المستشار» versions
            "SELECT string_agg(text_key || ':' || text_version, ',' ORDER BY created_at, idempotency_key) FROM hazem.turn_replies"));
    }

    [Fact]
    public async Task Legal_question_gets_b20_and_the_offer()
    {
        await Say("السلام عليكم");
        await Say("محمد أحمد علي حسن");
        // v1.30: the services list came after the name (not the offer), so the topic question follows the offer here
        Assert.Equal(["المستشار هو اللي هيجاوب حضرتك على ده في الاستشارة.", Offer, "ولو تحب، قولّي باختصار الموضوع عن إيه عشان المستشار يبقى عارفه."],
            Texts(await Say("ينفع أطلق؟")));
    }

    /// <summary>v1.58: the classifier's call leaves its tokens in hazem.ai_usage (the stub answers 400 prompt and 20 completion tokens).</summary>
    [Fact]
    public async Task V158_every_ai_call_of_a_turn_leaves_its_tokens()
    {
        await Say("السلام عليكم");
        Assert.Equal("classify|400|0|0|20", await db.ScalarAsync<string>(
            "SELECT kind || '|' || input_tokens || '|' || cache_read_tokens || '|' || cache_write_tokens || '|' || output_tokens FROM hazem.ai_usage ORDER BY created_at LIMIT 1"));
        // the stub's model has no known price: the tokens are counted, the cost is not
        Assert.Equal(1, await db.ScalarAsync<int>("SELECT count(*)::int FROM hazem.ai_usage WHERE cost_usd IS NULL"));
    }

    [Fact]
    public async Task Ai_down_still_answers()
    {
        await Say("السلام عليكم");
        await Say("محمد أحمد علي حسن");
        _factory.OpenAi.Down = true;
        Assert.Equal(["معلش، ممكن توضّحلي أكتر حضرتك محتاج إيه؟ وأنا معاك 🙏"], Texts(await Say("عايز أحجز"))); // «unclear» (v2, 0047)
        Assert.Equal("other|error", await db.ScalarAsync<string>(
            "SELECT intent || '|' || fallback_reason FROM hazem.classifications ORDER BY created_at DESC LIMIT 1"));
    }

    [Fact]
    public async Task Human_request_records_a_task_and_sends_nothing_while_its_text_is_inactive()
    {
        // v1.115, the owner's case: at 21:52, after the office's hours (10:00–20:00, 0085; another class empties them), the time
        // the office answers follows, and the task is due at its opening. With the text off, nothing: never that line alone.
        await db.SetAsync("booking.office_start_minute", "600");
        await db.SetAsync("booking.office_end_minute", "1200");
        await At(new DateTimeOffset(2026, 11, 19, 21, 52, 0, TimeSpan.FromHours(2)));
        await Say("السلام عليكم");
        await Say("محمد أحمد علي حسن");
        Assert.Equal(["تمام، بلّغت المكتب إن حضرتك عايز تكلم حد، وحد من المكتب هيرد على حضرتك هنا.", // v1.48 (0049)
                "المكتب بيرد من 10 الصبح لـ 8 بالليل، فحد من المكتب هيرد على حضرتك هنا بكرة من الساعة 10 الصبح 🙏"], // v1.115 (0086)
            Texts(await Say("عايز أكلم موظف")));
        Assert.Equal("human_requested|open|2026-11-20 08:00", await db.ScalarAsync<string>(
            "SELECT type || '|' || state || '|' || to_char(due_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI') FROM hazem.staff_tasks"));

        await db.ExecAsync("UPDATE hazem.approved_texts SET active = false WHERE key = 'human_request'");
        try
        {
            Assert.Empty(Texts(await Say("عايز أكلم موظف تاني")));
        }
        finally
        {
            await db.ExecAsync("UPDATE hazem.approved_texts SET active = true WHERE key = 'human_request' AND version = (SELECT max(version) FROM hazem.approved_texts WHERE key = 'human_request')");
        }
    }

    [Fact]
    public async Task V116_the_current_client_s_button_is_the_welcome_s_third_and_reaches_the_office_at_once()
    {
        // v1.116 (0087): «📁 أنا موكل حالي» under the welcome; pressed, read by code: its answer word for word, and a current
        // client's task with no staff member (his number is not on the list, B-14). 12:00 Cairo: no office hours line after it.
        await At(new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.FromHours(2)));
        var welcome = (await Say("السلام عليكم"))["actions"]!.AsArray().Last()!;
        Assert.Equal(["sv:menu", "sv:tell", "sv:client"], welcome["interactive"]!["choices"]!.AsArray().Select(c => (string?)c!["id"]));

        var pressed = await Post(new JsonArray(new JsonObject
        {
            ["wamid"] = $"wamid.T04-{_n + 1}", ["type"] = "interactive",
            ["interactive"] = new JsonObject { ["kind"] = "button_reply", ["id"] = "sv:client", ["title"] = "📁 أنا موكل حالي" },
        }));
        Assert.Equal(["تمام، بلّغت المكتب إن حضرتك عايز تتابع موضوعك، وحد من المكتب هيرد على حضرتك هنا. ولو تحب، اكتبلي اسم حضرتك وموضوع القضية عشان اللي هيرد يبقى عارف 🙏"],
            Texts(pressed));
        Assert.Equal("existing_client_message|open|", await db.ScalarAsync<string>(
            "SELECT type || '|' || state || '|' || coalesce(staff_id::text, '') FROM hazem.staff_tasks"));
    }

    /// <summary>One round of the bell's worker (off in tests).</summary>
    private async Task Alerts()
    {
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Office.Application.Panel.PanelAlerts>().RunAsync("http://127.0.0.1:8080", Ct);
    }

    // v1.112 (the owner, of a bell full of one client's tasks: «ليه في كل النوتيفيكيشنز دي؟ … ملعبكة» … «اعمل كدا»): his open
    // task of the same kind takes his next message instead of a new task, and its bell alert is made again
    [Fact]
    public async Task V112_his_next_request_of_the_same_kind_joins_his_open_task_and_its_alert_is_made_again()
    {
        await Say("السلام عليكم");
        await Say("محمد أحمد علي حسن");
        await Say("عايز أكلم موظف");
        await Alerts();
        var first = await db.ScalarAsync<long>("SELECT id FROM hazem.panel_alerts WHERE kind = 'task_human'");

        await Say("عايز أكلم موظف لو سمحت");
        Assert.Equal("1|1|0", await db.ScalarAsync<string>("""
            SELECT (SELECT count(*) FROM hazem.staff_tasks WHERE type = 'human_requested') || '|'
                || (SELECT count(*) FROM hazem.staff_task_turns) || '|'
                || (SELECT count(*) FROM hazem.panel_alerts WHERE kind = 'task_human')
            """)); // one task with his second message on it; its old alert taken away with it
        await Alerts();
        Assert.True(await db.ScalarAsync<long>("SELECT id FROM hazem.panel_alerts WHERE kind = 'task_human'") > first); // told again

        // the office finished it: his next request is a new task
        await db.ExecAsync("UPDATE hazem.staff_tasks SET state = 'done' WHERE type = 'human_requested'");
        await Say("عايز أكلم موظف تاني");
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM hazem.staff_tasks WHERE type = 'human_requested'"));
    }

    [Fact]
    public async Task T09_a_photo_reaches_no_ai_and_the_ai_never_sees_numbers_or_file_fields()
    {
        await Post(new JsonArray(new JsonObject
        {
            ["wamid"] = "wamid.T04-img", ["type"] = "image", ["caption"] = null, ["sent_at"] = "2026-10-22T12:00:00+03:00",
            ["media"] = new JsonObject
            {
                ["status"] = "stored", ["bucket"] = "office-sensitive", ["key"] = "wa/2026/10/abc.jpg",
                ["mime_type"] = "image/jpeg", ["size_bytes"] = 10, ["sha256"] = "ab", ["filename"] = "FILENAME-SECRET.jpg",
            },
        }));
        Assert.Empty(_factory.OpenAi.Requests);

        await Post(new JsonArray(
            new JsonObject { ["wamid"] = "wamid.T04-t", ["type"] = "text", ["text"] = "عايز أحجز رقمي 01012345678", ["sent_at"] = "2026-10-22T12:00:00+03:00" },
            new JsonObject
            {
                ["wamid"] = "wamid.T04-d", ["type"] = "document", ["caption"] = "العقد", ["sent_at"] = "2026-10-22T12:00:01+03:00",
                ["media"] = new JsonObject { ["status"] = "stored", ["bucket"] = "office-sensitive", ["key"] = "wa/2026/10/KEY-SECRET.pdf", ["filename"] = "FILENAME-SECRET.pdf", ["mime_type"] = "application/pdf" },
            }));
        var (auth, seen) = Assert.Single(_factory.OpenAi.Requests);
        Assert.Equal("Bearer " + ApiFactory.OpenAiKey, auth);
        // v1.41: the message comes after its context; the leaks below are checked on all the AI saw
        Assert.Equal("عايز أحجز رقمي [رقم]\nالعقد", Office.Application.Understanding.AiContext.MessageOf(seen));
        foreach (var leak in new[] { "0101", "KEY-SECRET", "FILENAME-SECRET", "office-sensitive", "application/pdf", "wa/2026" })
        {
            Assert.DoesNotContain(leak, seen);
        }
    }

    [Fact]
    public async Task Classification_log_and_api_logs_hold_no_client_text_and_no_name()
    {
        await Say("السلام عليكم TEXT-SECRET");
        await Say("محمد أحمد علي حسن");
        var rows = await db.ScalarAsync<string>("SELECT string_agg(row_to_json(c)::text, '\n') FROM hazem.classifications c");
        Assert.Contains("\"full_name_present\":true", rows);
        Assert.Contains($"\"prompt_version\":\"{OpenAiIntentClassifier.PromptVersion}\"", rows);
        var logs = string.Join("\n", _factory.Logs.Lines);
        foreach (var secret in new[] { "TEXT-SECRET", "محمد", "CONTACT-SECRET", Client, ApiFactory.OpenAiKey })
        {
            Assert.DoesNotContain(secret, rows);
            Assert.DoesNotContain(secret, logs);
        }
    }

    [Fact]
    public async Task A_text_that_cannot_be_sent_is_logged_by_key_and_reason()
    {
        await Say("السلام عليكم");
        await Say("محمد أحمد علي حسن");
        await db.ExecAsync("UPDATE hazem.approved_texts SET active = false WHERE key = 'thanks'");
        try
        {
            Assert.Empty(Texts(await Say("شكرا")));
        }
        finally
        {
            await db.ExecAsync("UPDATE hazem.approved_texts SET active = true WHERE key = 'thanks'");
        }

        var logs = string.Join("\n", _factory.Logs.Lines);
        Assert.Contains("text thanks not sent: inactive_or_missing", logs);
        Assert.DoesNotContain("شكرا", logs);
    }

    [Fact]
    public async Task A_number_outside_hazem_recipients_gets_no_answer()
    {
        Assert.Empty(Texts(await Say("السلام عليكم", waId: "201000000079")));
        Assert.Empty(_factory.OpenAi.Requests);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM hazem.persons"));
    }

    [Fact]
    public async Task Replayed_turn_returns_the_same_actions_and_changes_nothing_twice()
    {
        var turn = new JsonObject
        {
            ["turn_id"] = "wt:00000000-0000-0000-0004-999999999999", ["wa_id"] = Client,
            ["messages"] = new JsonArray(new JsonObject { ["wamid"] = "wamid.T04-r", ["type"] = "text", ["text"] = "السلام عليكم" }),
        };
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _n8n.PostAsJsonAsync("/api/hazem/turns", turn, Ct)));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        // one turn, one person, its two replies (v1.21: the salam returned, then the welcome) once, no name ask (v1.32)
        Assert.Equal("1|1|2|0", await db.ScalarAsync<string>("""
            SELECT (SELECT count(*) FROM hazem.turns) || '|' || (SELECT count(*) FROM hazem.persons) || '|' ||
                   (SELECT count(*) FROM hazem.turn_replies) || '|' || (SELECT name_asks FROM hazem.intakes)
            """));
    }

    // ---------- migration 0025: «انسى الرقم ده» (test environment) ----------

    [Fact]
    public async Task Forget_wa_id_deletes_every_row_of_the_number_and_hazem_starts_again()
    {
        await Say("السلام عليكم");
        await Say("محمد أحمد علي حسن");
        await Say("عايز أحجز استشارة");
        var counts = $"""
            SELECT (SELECT count(*) FROM hazem.persons WHERE wa_id = '{Client}') || '|' ||
                   (SELECT count(*) FROM hazem.turns WHERE wa_id = '{Client}') || '|' ||
                   (SELECT count(*) FROM hazem.turn_replies r JOIN hazem.turns t USING (turn_id) WHERE t.wa_id = '{Client}') || '|' ||
                   (SELECT count(*) FROM hazem.intakes i JOIN hazem.persons p ON p.id = i.person_id WHERE p.wa_id = '{Client}')
            """;
        Assert.Equal("1|3|", (await db.ScalarAsync<string>(counts))![..4]);

        var result = await db.ScalarAsync<string>($"SELECT hazem.forget_wa_id('{Client}')::text");
        Assert.Contains("\"persons\": 1", result, StringComparison.Ordinal);
        Assert.Contains("\"calendar_events\": []", result, StringComparison.Ordinal);
        Assert.Equal("0|0|0|0", await db.ScalarAsync<string>(counts));

        // From the start again: the welcome, as a new number.
        Assert.Equal(["وعليكم السلام ورحمة الله وبركاته", Welcome], Texts(await Say("السلام عليكم")));
    }

    [Fact]
    public async Task Forget_wa_id_refuses_anything_but_digits_or_a_bsuid()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => db.ScalarAsync<string>("SELECT hazem.forget_wa_id('201%')::text"));
        Assert.Contains("digits (e.g. 201012345678) or a BSUID", error.Message, StringComparison.Ordinal); // v1.37
    }

    // ---------- migration 0005 ----------

    [Fact]
    public async Task Every_active_text_is_word_for_word_in_decisions()
    {
        // v1.12 for the texts of 1.4 (booking_confirmed is still active, not sent), v1.16 for B-11 (TASK 11) and B-18 (TASK 12),
        // v1.21 (it holds v1.20's B-11.1 closing text too) for B-01.6's greetings.
        var decisions = await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.12.md"), Ct)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.16.md"), Ct)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.22.md"), Ct)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.25.md"), Ct) // B-08 / B-23 / B-18 of 1.25
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.28.md"), Ct) // B-23's case offer of 1.28
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.29.md"), Ct) // B-01 / B-02 of 1.29
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.30.md"), Ct) // the services list of 1.30
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.31.md"), Ct) // B-01.7 and B-26 of 1.31
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.32.md"), Ct) // the welcome and «المستشار» of 1.32
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.33.md"), Ct) // B-09's urgent call-back of 1.33
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.35.md"), Ct) // the two texts reworded in 1.35
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.37.md"), Ct) // the number asked of a username client (1.37)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.39.md"), Ct) // B-28: the situation replies and the wordings (1.39)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.42.md"), Ct) // B-09: urgent_later (1.42)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.43.md"), Ct) // B-16: btn_start_order (1.43)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.45.md"), Ct) // B-28: the transfer under review and the topic line (1.45)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.46.md"), Ct) // B-31: no loops (1.46)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.47.md"), Ct) // B-32: typed choices (1.47)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.48.md"), Ct) // B-12: the handoff texts (1.48)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.49.md"), Ct) // B-23: the urgent offer, the phone call (1.49)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.52.md"), Ct) // B-33: no_pressure, price_objection (1.52)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.53.md"), Ct) // B-34: free_answer, office_playbook (1.53)
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.57.md"), Ct) // v1.57: the third part of the playbook
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.67.md"), Ct) // v1.67: why the time asked is not booked
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.68.md"), Ct) // v1.68: the Urfi wife's past, a widow
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.71.md"), Ct) // v1.71: urf_guardian_closed
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.75.md"), Ct) // v1.75: urf_answer_corrected
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.76.md"), Ct) // v1.76: ask_which_meaning
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.82.md"), Ct) // v1.82: urf_guardian_can
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.84.md"), Ct) // v1.84: urf_option_can, urf_guardian_cannot, urf_age_cannot
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.86.md"), Ct) // v1.86: urf_guardian_needed
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.87.md"), Ct) // v1.87: urf_ask_guardian_other
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.90.md"), Ct) // v1.90: urf_witnesses_needed
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.93.md"), Ct) // v1.93: the welcome without «المساعد الرقمي»
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.99.md"), Ct) // v1.99: situation_past
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.111.md"), Ct) // v1.111: service_order_opened
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.115.md"), Ct) // v1.115: office_answers_later, ask_need
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.116.md"), Ct) // v1.116: btn_existing_client, existing_client_follow
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.117.md"), Ct) // v1.117: office_answers_last_hour, staff_joined, hazem_back
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.119.md"), Ct) // v1.119: urf_bring_paper, urf_paper_at_office
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.121.md"), Ct) // v1.121 (B-04.1): the 33 case_status_* drafts
                        + await File.ReadAllTextAsync(RepoFile("docs", "decisions", "DECISIONS-v1.122.md"), Ct); // v1.122: booking_call_again
        decisions = decisions.Replace("\r\n", "\n", StringComparison.Ordinal); // a Windows checkout (core.autocrlf) has CRLF; the texts have \n
        await using var c = new NpgsqlConnection(db.ApiConnectionString);
        await c.OpenAsync(Ct);
        await using var cmd = new NpgsqlCommand("SELECT key, text FROM hazem.approved_texts WHERE active AND source LIKE 'DECISIONS%'", c);
        await using var r = await cmd.ExecuteReaderAsync(Ct);
        // TASK 08: the system fills B-08's [brackets] itself; stored as {{slots}}, they read back as DECISIONS writes them.
        var slots = new Dictionary<string, string>
        {
            ["{{service}}"] = "[الخدمة]", ["{{day}}"] = "[اليوم]", ["{{time}}"] = "[الساعة]", ["{{amount}}"] = "[المبلغ]",
            ["{{instapay}}"] = "[العنوان]", ["{{wallet}}"] = "[الرقم]",
            ["{{attendees}}"] = "الزوج والزوجة والولي [والشاهدين]", // TASK 11: B-11.7, filled from the answers (a divorce: «الطرفين»)
            ["{{details}}"] = "[التفاصيل]", // TASK 12: B-18's details line (the office, the call, or who comes)
            ["{{first_name}}"] = "[الاسم الأول]", // 1.31 (B-01.7): the first word of the stored name
            // 1.33 (B-09): when the lawyer answers urgent calls, and the urgent alert's client.
            ["{{opens}}"] = "[بداية الشغل]", ["{{name}}"] = "[الاسم]", ["{{phone}}"] = "[الرقم]",
            // 1.25: where the lawyer calls, and the office's details in the meeting's confirmation.
            ["{{call_app}}"] = "[واتساب على نفس الرقم ده / FaceTime على نفس الرقم ده / لينك Google Meet ده: …]",
            ["{{address}}"] = "[العنوان]", ["{{map}}"] = "[الخريطة]", ["{{office_phone}}"] = "[رقم تليفون المكتب]",
            // TASK 06: B-23's prices, filled from the panel's price list (its starting values are DECISIONS' numbers).
            ["{{price_phone}}"] = "500", ["{{price_office}}"] = "1,000", ["{{price_urgent}}"] = "1,000", ["{{price_review_min}}"] = "1,500",
            ["{{price_review_max}}"] = "3,000", ["{{price_drafting_from}}"] = "3,000", ["{{price_notice}}"] = "2,000",
            ["{{price_opinion}}"] = "2,000", ["{{price_urf_office}}"] = "5,000", ["{{price_urf_own}}"] = "4,000",
            // 1.39 (B-28): how Hazem calls the client (with its space, or nothing) and the situation's own values.
            ["{{changed}}"] = "[اللي اتعدّل]", ["{{meanings}}"] = "[المعاني]", // v1.75, v1.76 // v1.75: what he corrected in the Urfi answers
            ["{{call}}"] = " [النداء]", ["{{when}}"] = "[الوقت]", ["{{deadline}}"] = "[آخر وقت]", ["{{status}}"] = "[الحالة]",
            ["{{closes}}"] = "[نهاية الشغل]", // v1.115: the office's hours said after a promise of a person, outside them
            ["{{paper}}"] = "[الورقة]", // v1.119: the Urfi paper brought to the office (UrfCase.Paper)
            // v1.121 (B-04.1): the case status, filled from Watheq
            ["{{left}}"] = "[المحاولات الفاضلة]", ["{{minutes}}"] = "[الدقايق]", ["{{cases}}"] = "[القضايا]", ["{{case_number}}"] = "[رقم القضية]",
            ["{{court}}"] = "[المحكمة]", ["{{file_number}}"] = "[رقم الملف]", ["{{date}}"] = "[التاريخ]", ["{{next_date}}"] = "[تاريخ الجلسة الجاية]",
            ["{{requirements}}"] = "[المطلوب]",
            ["{{decision}}"] = "[القرار]", ["{{count}}"] = "[العدد]", // v1.122: a hearing's decision in a few words, the hearings shown
        };
        var count = 0;
        while (await r.ReadAsync(Ct))
        {
            count++;
            var text = slots.Aggregate(r.GetString(1), (t, s) => t.Replace(s.Key, s.Value, StringComparison.Ordinal));
            Assert.True(decisions.Contains(text, StringComparison.Ordinal), $"{r.GetString(0)} is not word for word in DECISIONS");
        }

        Assert.Equal(208, count); // v1.122: the 14 case_status_h_* drafts + booking_call_again + v1.121: the 33 case_status_* drafts + v1.119: urf_bring_paper and urf_paper_at_office + v1.117: office_answers_last_hour, staff_joined and hazem_back + v1.116: btn_existing_client and existing_client_follow + v1.115: office_answers_later and ask_need + v1.111: service_order_opened + v1.99: situation_past + v1.90: urf_witnesses_needed + v1.87: urf_ask_guardian_other + v1.86: urf_guardian_needed + v1.84: urf_option_can, urf_guardian_cannot and urf_age_cannot + v1.82: urf_guardian_can + v1.76: ask_which_meaning + v1.75: urf_answer_corrected + v1.71: urf_guardian_closed + v1.68: btn_urf_divorced v2 and btn_urf_widow (urf_ask_wife_past v2 one for one) + v1.67: booking_time_passed and booking_time_taken + v1.57: office_playbook_more2 + v1.53 (B-34): free_answer, office_playbook and office_playbook_more + v1.52 (B-33): no_pressure and price_objection + v1.49 (B-23): the two urgent offers, btn_book_urgent, ask_call_app_phone, btn_app_phone, btn_apps_list + v1.48 (B-12): handoff_waiting, no_personal_number, human_request v2 + v1.47 (B-32): booking_step_again + v1.46 (B-31): office_privacy, service_detail, urf_step_again and unclear v2 + situation_review and situation_ask_topic of v1.45 (situation_confirmed and situation_urgent reworded, one for one) + btn_start_order of v1.43 + urgent_later of v1.42 + the 11 of v1.39 (B-28) + 3 of v1.37 (ask_phone, ask_phone_again, phone_needed_for_call) + 8 (TASK 04) + B-04 question + the two B-25 texts (TASK 05a) + B-08 and B-22 (TASK 08) + B-11 (TASK 11) + B-18 (TASK 12) + B-11.1 (v1.20) + 9 greetings B-01.6 (v1.21) + 5 of v1.22 + 8 of v1.25 + 3 of v1.28 + ask_name_again of v1.29 (welcome_ask_name's v2 replaced its v1) + the 22 of the services list (v1.30: 13 texts and 9 price lines) + 11 of v1.31 (welcome_back and the 10 of the rating) + 2 of v1.32 (welcome, welcome_choose and ask_name_booking added, welcome_ask_name switched off; services_menu's v2 replaced its v1, and every «المستشار» text replaced its own «الأستاذ» version one for one) + the 10 of v1.33 (B-09: 6 texts, the alert and its 3 buttons); v1.35: ask_name_again and urgent_waiting reworded, one for one
    }

    [Fact]
    public async Task No_active_text_has_an_open_office_placeholder() =>
        Assert.Equal(0L, await db.ScalarAsync<long>(
            @"SELECT count(*) FROM hazem.approved_texts WHERE active AND regexp_replace(text, '\{\{[a-z_]+\}\}', '', 'g') ~ '\{\{|\['"));

    [Fact]
    public async Task Migration_0007_activated_exactly_the_23_proposals_approved_by_the_owner() =>
        // TASK 06: six of them quote a price and have a newer version with the price slots (0018): the key is what stays active.
        Assert.Equal("23|23", await db.ScalarAsync<string>("""
            SELECT count(*) FILTER (WHERE EXISTS (SELECT 1 FROM hazem.approved_texts n WHERE n.key = t.key AND n.active)) || '|' || count(*)
              FROM hazem.approved_texts t
             WHERE t.source LIKE 'proposal TASK 04%' AND t.updated_by = 'owner approval 2026-10-22'
            """));

    [Theory]
    [InlineData("persons")]
    [InlineData("approved_texts")]
    [InlineData("classifications")]
    public async Task Office_app_is_blocked_and_readonly_can_read_the_new_tables(string table)
    {
        await using (var app = new NpgsqlConnection(db.AppConnectionString))
        {
            await app.OpenAsync(Ct);
            await using var cmd = new NpgsqlCommand($"SELECT count(*) FROM hazem.{table}", app);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteScalarAsync(Ct))).SqlState);
        }

        Assert.True(await db.ScalarAsync<bool>($"SELECT has_table_privilege('office_readonly', 'hazem.{table}', 'SELECT') AND NOT has_table_privilege('office_readonly', 'hazem.{table}', 'INSERT') AND has_table_privilege('office_api', 'hazem.{table}', 'INSERT')"));
    }

    private static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(Environment.GetEnvironmentVariable("OFFICE_TEST_REPO_DIR") ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"{Path.Combine(parts)} not found; set OFFICE_TEST_REPO_DIR.");
    }
}
