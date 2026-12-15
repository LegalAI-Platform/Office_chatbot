using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Office.Application.Ports;
using Office.Application.Responders;
using Office.Application.Turns;
using Office.Application.UseCases;
using Office.Infrastructure.N8n;

namespace Office.IntegrationTests;

/// <summary>The real API and database (schema hazem as office_api); n8n is faked at the HTTP boundary.</summary>
[Collection(nameof(HazemApiTests))]
public sealed class HazemApiTests(TestDatabase db) : IAsyncLifetime
{
    private const string Recipient = "201000000051";
    private ApiFactory _factory = null!;
    private HttpClient _n8n = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await db.ExecAsync("TRUNCATE hazem.turns, hazem.ai_usage, hazem.generated_replies, hazem.send_results");
        await db.SetEchoAsync(false, "");
        await db.SetAsync("responder", "echo"); // these are the TASK 02/03 echo tests (TASK 04: responder setting)
        _factory = new ApiFactory(db);
        _n8n = _factory.CreateN8nClient();
    }

    public async ValueTask DisposeAsync()
    {
        _n8n.Dispose();
        await _factory.DisposeAsync();
    }

    private static JsonObject Turn(string turnId, string waId = Recipient, string text = "عايز أحجز استشارة") => new()
    {
        ["turn_id"] = turnId,
        ["wa_id"] = waId,
        ["contact_name"] = "Test Client",
        ["messages"] = new JsonArray(new JsonObject
        {
            ["wamid"] = "wamid." + turnId,
            ["type"] = "text",
            ["text"] = text,
            ["sent_at"] = "2026-10-20T10:15:00+03:00",
        }),
    };

    private async Task<(HttpStatusCode Status, JsonNode? Body)> PostTurn(HttpClient client, JsonObject turn)
    {
        var r = await client.PostAsJsonAsync("/api/hazem/turns", turn, Ct);
        var text = await r.Content.ReadAsStringAsync(Ct);
        return (r.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    // ---------- authentication ----------

    [Fact]
    public async Task Turn_without_the_token_is_401_and_stores_nothing()
    {
        using var anonymous = _factory.CreateClient();
        var (status, _) = await PostTurn(anonymous, Turn("wa:noauth"));
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM hazem.turns"));
    }

    [Fact]
    public async Task Turn_with_a_wrong_token_is_401()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(N8nWhatsAppGateway.TokenHeader, ApiFactory.N8nToken); // the other direction's secret
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostTurn(client, Turn("wa:wrongauth"))).Status);
    }

    [Fact]
    public async Task Send_results_without_the_token_is_401()
    {
        using var anonymous = _factory.CreateClient();
        var r = await anonymous.PostAsJsonAsync("/api/hazem/send-results", new { results = Array.Empty<object>() }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    // ---------- turns ----------

    [Fact]
    public async Task Invalid_turn_is_400_with_the_field_name()
    {
        var (status, body) = await PostTurn(_n8n, Turn("wa:bad", waId: "12ab"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.NotNull(body?["errors"]?["wa_id"]);
    }

    [Fact]
    public async Task Turn_is_stored_and_answers_nothing_while_echo_is_off()
    {
        var (status, body) = await PostTurn(_n8n, Turn("wa:quiet"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("processed", (string?)body!["status"]);
        Assert.Empty(body["actions"]!.AsArray());
        Assert.Equal("none|عايز أحجز استشارة", await db.ScalarAsync<string>(
            "SELECT responder || '|' || (messages->0->>'text') FROM hazem.turns WHERE turn_id = 'wa:quiet'"));
    }

    [Fact]
    public async Task Echo_answers_a_listed_number_and_a_replay_returns_the_same_action()
    {
        await db.SetEchoAsync(true, Recipient);
        var (_, first) = await PostTurn(_n8n, Turn("wa:echo"));
        var action = Assert.Single(first!["actions"]!.AsArray())!;
        Assert.Equal("send_text", (string?)action["type"]);
        Assert.Equal(EchoResponder.EchoText, (string?)action["text"]);
        Assert.Equal("hazem:wa:echo:0", (string?)action["idempotency_key"]);
        Assert.Equal("wamid.wa:echo", (string?)action["context_wamid"]);

        await db.SetEchoAsync(false, "");
        var (status, second) = await PostTurn(_n8n, Turn("wa:echo"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("duplicate", (string?)second!["status"]);
        Assert.Equal(first["actions"]!.ToJsonString(), second["actions"]!.ToJsonString());
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM hazem.turns WHERE turn_id = 'wa:echo'"));
    }

    [Fact]
    public async Task Echo_never_answers_a_number_that_is_not_listed()
    {
        await db.SetEchoAsync(true, Recipient);
        var (_, body) = await PostTurn(_n8n, Turn("wa:stranger", waId: "201000000059"));
        Assert.Empty(body!["actions"]!.AsArray());
    }

    [Fact]
    public async Task Two_identical_turns_at_the_same_time_store_one_row()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostTurn(_n8n, Turn("wa:race"))));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.Single(results, r => (string?)r.Body!["status"] == "processed");
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM hazem.turns WHERE turn_id = 'wa:race'"));
    }

    // ---------- TASK 03: grouped turns with media ----------

    private static JsonObject MediaTurn(string turnId) => new()
    {
        ["turn_id"] = turnId,
        ["wa_id"] = Recipient,
        ["contact_name"] = "Test Client",
        ["messages"] = new JsonArray(
            new JsonObject { ["wamid"] = "wamid.m1", ["type"] = "text", ["text"] = "دي بطاقتي", ["sent_at"] = "2026-10-20T10:15:00+03:00", ["context_wamid"] = null },
            new JsonObject
            {
                ["wamid"] = "wamid.m2", ["type"] = "image", ["caption"] = "CAPTION-SECRET", ["sent_at"] = "2026-10-20T10:15:02+03:00",
                ["media"] = new JsonObject
                {
                    ["status"] = "stored", ["bucket"] = "office-sensitive", ["key"] = "wa/2026/10/0b6c.jpg",
                    ["mime_type"] = "image/jpeg", ["size_bytes"] = 1234, ["sha256"] = "ab",
                },
            },
            new JsonObject
            {
                ["wamid"] = "wamid.m3", ["type"] = "document", ["caption"] = null, ["sent_at"] = "2026-10-20T10:15:03+03:00",
                ["media"] = new JsonObject { ["status"] = "too_large", ["mime_type"] = "application/pdf", ["size_bytes"] = 73400320, ["filename"] = "FILENAME-SECRET.pdf" },
            },
            new JsonObject
            {
                ["wamid"] = "wamid.m4", ["type"] = "audio", ["sent_at"] = "2026-10-20T10:15:04+03:00",
                ["media"] = new JsonObject { ["status"] = "stored", ["bucket"] = "office-media", ["key"] = "wa/2026/10/1a2b.ogg", ["mime_type"] = "audio/ogg", ["voice"] = true },
                ["transcript"] = new JsonObject { ["status"] = "done", ["text"] = "TRANSCRIPT-SECRET عايز أحجز", ["language"] = "ar" },
            }),
    };

    [Fact]
    public async Task Grouped_turn_with_media_is_stored_and_echoed_from_the_transcript()
    {
        await db.SetEchoAsync(true, Recipient);
        var (status, body) = await PostTurn(_n8n, MediaTurn("wt:00000000-0000-0000-0000-000000000001"));
        Assert.Equal(HttpStatusCode.OK, status);
        var action = Assert.Single(body!["actions"]!.AsArray())!;
        Assert.StartsWith(EchoResponder.EchoVoicePrefix + "TRANSCRIPT-SECRET", (string?)action["text"]);
        Assert.Equal("4|office-sensitive|too_large", await db.ScalarAsync<string>("""
            SELECT jsonb_array_length(messages) || '|' || (messages->1->'media'->>'bucket') || '|' || (messages->2->'media'->>'status')
              FROM hazem.turns WHERE turn_id = 'wt:00000000-0000-0000-0000-000000000001'
            """));
    }

    [Fact]
    public async Task Media_turn_with_a_url_in_a_reference_is_400()
    {
        var turn = MediaTurn("wt:00000000-0000-0000-0000-000000000002");
        turn["messages"]![1]!["media"]!["key"] = "https://garage:3900/office-sensitive/x.jpg";
        var (status, body) = await PostTurn(_n8n, turn);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.NotNull(body?["errors"]?["messages[1].media.key"]);
    }

    [Fact]
    public async Task Logs_never_contain_captions_transcripts_file_names_or_text()
    {
        await db.SetEchoAsync(true, Recipient);
        await PostTurn(_n8n, MediaTurn("wt:00000000-0000-0000-0000-000000000003"));
        var all = string.Join("\n", _factory.Logs.Lines);
        Assert.Contains("wt:00000000-0000-0000-0000-000000000003", all); // the turn was logged
        Assert.Contains("text,image,document,audio", all);              // types only
        foreach (var secret in new[] { "CAPTION-SECRET", "TRANSCRIPT-SECRET", "FILENAME-SECRET", "دي بطاقتي", Recipient })
        {
            Assert.DoesNotContain(secret, all);
        }
    }

    // ---------- send results ----------

    [Fact]
    public async Task Send_results_are_recorded_once_per_key_and_updated()
    {
        async Task Report(string status, bool ok) => Assert.Equal(HttpStatusCode.OK, (await _n8n.PostAsJsonAsync("/api/hazem/send-results", new JsonObject
        {
            ["turn_id"] = "wa:results",
            ["results"] = new JsonArray(new JsonObject
            {
                ["idempotency_key"] = "hazem:wa:results:0",
                ["ok"] = ok,
                ["wamid"] = "wamid.OUT-1",
                ["status"] = status,
                ["error_code"] = ok ? null : "RATE_LIMIT",
            }),
        }, Ct)).StatusCode);

        await Report("failed", ok: false);
        await Report("sent", ok: true);
        Assert.Equal("1|sent|true|n8n|wa:results", await db.ScalarAsync<string>("""
            SELECT count(*) OVER () || '|' || status || '|' || ok || '|' || reported_by || '|' || turn_id
              FROM hazem.send_results WHERE idempotency_key = 'hazem:wa:results:0'
            """));
    }

    [Fact]
    public async Task V144_a_reply_that_never_reached_the_client_is_one_task_for_the_office()
    {
        // «احمد امين» (2026-11-01 15:33): a reply timed out at Meta and nobody in the office knew.
        await db.ExecAsync($"""
            INSERT INTO hazem.persons (id, wa_id) VALUES ('{Guid.NewGuid()}', '201000000144') ON CONFLICT DO NOTHING;
            INSERT INTO hazem.turns (turn_id, wa_id, messages, status, responder, actions)
            VALUES ('wt:v144', '201000000144', '[]', 'processed', 'hazem', '[]') ON CONFLICT DO NOTHING;
            """);
        async Task Report(int part, bool ok) => Assert.Equal(HttpStatusCode.OK, (await _n8n.PostAsJsonAsync("/api/hazem/send-results", new JsonObject
        {
            ["turn_id"] = "wt:v144",
            ["results"] = new JsonArray(new JsonObject
            {
                ["idempotency_key"] = $"hazem:wt:v144:{part}", ["ok"] = ok, ["status"] = ok ? "sent" : "failed",
                ["error_code"] = ok ? null : "NETWORK_OR_UNKNOWN",
            }),
        }, Ct)).StatusCode);

        await Report(0, ok: true);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM hazem.staff_tasks WHERE turn_id = 'wt:v144'"));
        await Report(1, ok: false);
        await Report(1, ok: false); // reported again: still one task
        Assert.Equal("booking_message_failed|1", await db.ScalarAsync<string>(
            "SELECT min(type) || '|' || count(*) FROM hazem.staff_tasks WHERE turn_id = 'wt:v144'"));
        await db.ExecAsync("""
            DELETE FROM hazem.staff_tasks WHERE turn_id = 'wt:v144';
            DELETE FROM hazem.send_results WHERE turn_id = 'wt:v144';
            DELETE FROM hazem.turns WHERE turn_id = 'wt:v144';
            DELETE FROM hazem.persons WHERE wa_id = '201000000144';
            """);
    }

    // ---------- API -> n8n ----------

    [Fact]
    public async Task Outbound_send_calls_n8n_with_its_own_token_and_records_the_result()
    {
        using var scope = _factory.Services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<SendOutbound>().SendAsync(
            new OutboundMessage(ActionType.SendText, Recipient, "test:outbound:1", "integration-test", Text: "hello"), Ct);

        Assert.True(result.Ok);
        var call = Assert.Single(_factory.N8n.Requests);
        Assert.Equal(ApiFactory.N8nUrl, call.Url);
        Assert.Equal(ApiFactory.N8nToken, call.Token);
        var sent = JsonNode.Parse(call.Body)!;
        Assert.Equal("send_text", (string?)sent["type"]);
        Assert.Equal("test:outbound:1", (string?)sent["idempotency_key"]);
        Assert.Equal("true|api|" + result.Wamid, await db.ScalarAsync<string>(
            "SELECT ok || '|' || reported_by || '|' || wamid FROM hazem.send_results WHERE idempotency_key = 'test:outbound:1'"));
    }

    [Fact]
    public async Task Outbound_send_refused_by_n8n_is_recorded_as_failed()
    {
        _factory.N8n.Responder = _ => new HttpResponseMessage(HttpStatusCode.Forbidden);
        using var scope = _factory.Services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<SendOutbound>().SendAsync(
            new OutboundMessage(ActionType.SendText, Recipient, "test:outbound:403", "integration-test", Text: "hello"), Ct);

        Assert.False(result.Ok);
        Assert.Equal("N8N_HTTP_403", result.ErrorCode);
        Assert.Single(_factory.N8n.Requests); // 403 is not retried
    }

    // ---------- database boundaries and health ----------

    [Fact]
    public async Task Office_api_has_no_access_to_the_whatsapp_tables()
    {
        await using var c = new NpgsqlConnection(db.ApiConnectionString);
        await c.OpenAsync(Ct);
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM app.wa_inbound_messages", c);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteScalarAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    public async Task Office_app_has_no_access_to_the_api_tables()
    {
        await using var c = new NpgsqlConnection(db.AppConnectionString);
        await c.OpenAsync(Ct);
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM hazem.turns", c);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteScalarAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    public async Task V119_the_api_reads_only_when_each_window_ends_and_still_no_whatsapp_table()
    {
        const string asked = "201000000991", other = "201000000992"; // made-up numbers
        var last = DateTimeOffset.UtcNow.AddHours(-3);
        await using (var app = new NpgsqlConnection(db.AppConnectionString))
        {
            await app.OpenAsync(Ct);
            await using var ins = new NpgsqlCommand("""
                INSERT INTO app.wa_contact_windows (wa_id, last_inbound_at) VALUES (@a, @t), (@b, @t)
                ON CONFLICT (wa_id) DO UPDATE SET last_inbound_at = EXCLUDED.last_inbound_at
                """, app);
            ins.Parameters.AddWithValue("a", asked);
            ins.Parameters.AddWithValue("b", other);
            ins.Parameters.AddWithValue("t", last);
            await ins.ExecuteNonQueryAsync(Ct);
        }

        await using var c = new NpgsqlConnection(db.ApiConnectionString);
        await c.OpenAsync(Ct);
        await using (var fn = new NpgsqlCommand("SELECT wa_id, until FROM app.wa_window_until(@ids)", c))
        {
            fn.Parameters.AddWithValue("ids", new[] { asked });
            await using var r = await fn.ExecuteReaderAsync(Ct);
            Assert.True(await r.ReadAsync(Ct));
            Assert.Equal(asked, r.GetString(0));
            Assert.Equal(last.AddHours(24).ToUnixTimeSeconds(), new DateTimeOffset(r.GetDateTime(1), TimeSpan.Zero).ToUnixTimeSeconds());
            Assert.False(await r.ReadAsync(Ct)); // only the numbers asked
        }

        await using var table = new NpgsqlCommand("SELECT count(*) FROM app.wa_contact_windows", c);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => table.ExecuteScalarAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    public async Task V121_the_case_session_store_reads_the_real_table()
    {
        // v1.121 (B-04.1): every read and write of CaseSessionStore on the real schema (the v1.119 lesson: raw SQL with fakes only).
        const string wa = "201000000994", hidden = "EG.case994"; // made up
        await db.ExecAsync($"DELETE FROM hazem.case_status_sessions WHERE wa_id IN ('{wa}', '{hidden}');");
        try
        {
            using var scope = _factory.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<Office.Application.CaseStatus.ICaseSessionStore>();
            Assert.Null(await store.LoadAsync(wa, Ct));

            var at = DateTimeOffset.UtcNow;
            var cases = new List<Office.Application.CaseStatus.WatheqCase>
            {
                new("c1", "WTQ-1", "رقم 1 لسنة 2026", null, new("2026-12-09", "adjourned", null, true), null, new("2027-01-10", "09:00", "مستند")),
            };
            await store.SaveAsync(new(wa, Office.Application.CaseStatus.CaseStep.PickCase, true, "tok", at.AddMinutes(5), cases, 2, at), Ct);
            var s = await store.LoadAsync(wa, Ct);
            Assert.NotNull(s);
            Assert.Equal((Office.Application.CaseStatus.CaseStep.PickCase, true, "tok", 2), (s.Step, s.Linked, s.Token, s.Asked));
            Assert.Equal("09:00", Assert.Single(s.Cases!).NextHearing!.Time);

            await store.SaveAsync(s with { Step = Office.Application.CaseStatus.CaseStep.None, Token = null, TokenUntil = null, Cases = null }, Ct);
            s = await store.LoadAsync(wa, Ct);
            Assert.Equal((Office.Application.CaseStatus.CaseStep.None, (string?)null, true), (s!.Step, s.Token, s.Linked));
            Assert.Null(s.Cases);

            // v1.122 (migration 0096): his cases just told
            await store.SaveAsync(s with { Step = Office.Application.CaseStatus.CaseStep.Told }, Ct);
            Assert.Equal(Office.Application.CaseStatus.CaseStep.Told, (await store.LoadAsync(wa, Ct))!.Step);

            // v1.122 (migration 0097): the items told one by one
            await store.SaveAsync(s with { Step = Office.Application.CaseStatus.CaseStep.Told,
                ItemsTold = [Office.Application.CaseStatus.CaseField.Requirements, Office.Application.CaseStatus.CaseField.NextHearing] }, Ct);
            Assert.Equal([Office.Application.CaseStatus.CaseField.Requirements, Office.Application.CaseStatus.CaseField.NextHearing],
                (await store.LoadAsync(wa, Ct))!.ItemsTold);
            await store.SaveAsync(s with { Step = Office.Application.CaseStatus.CaseStep.Told, ItemsTold = null }, Ct);
            Assert.Null((await store.LoadAsync(wa, Ct))!.ItemsTold);

            await store.SaveAsync(new(hidden, Office.Application.CaseStatus.CaseStep.AskPhone, false, null, null, null, 1, at), Ct);
            Assert.Equal(Office.Application.CaseStatus.CaseStep.AskPhone, (await store.LoadAsync(hidden, Ct))!.Step);
        }
        finally
        {
            await db.ExecAsync($"DELETE FROM hazem.case_status_sessions WHERE wa_id IN ('{wa}', '{hidden}');");
        }
    }
    [Fact]
    public async Task V119_the_follow_up_store_reads_the_real_tables()
    {
        // 2026-12-09: the labels worker failed every minute on the server («The required column 'conversation_id' was not
        // present»): its queries were tested with fakes only. Here every read and write of the store runs on the real schema.
        const string wa = "201000000992", other = "201000000993"; // made-up numbers
        var last = DateTimeOffset.UtcNow.AddHours(-3);
        await using (var app = new NpgsqlConnection(db.AppConnectionString))
        {
            await app.OpenAsync(Ct);
            await using var ins = new NpgsqlCommand("""
                INSERT INTO app.wa_contact_windows (wa_id, last_inbound_at) VALUES (@a, @t)
                ON CONFLICT (wa_id) DO UPDATE SET last_inbound_at = EXCLUDED.last_inbound_at
                """, app);
            ins.Parameters.AddWithValue("a", wa);
            ins.Parameters.AddWithValue("t", last);
            await ins.ExecuteNonQueryAsync(Ct);
        }

        await db.ExecAsync($"""
            DELETE FROM hazem.follow_ups WHERE wa_id IN ('{wa}', '{other}');
            DELETE FROM hazem.chatwoot_threads WHERE wa_id IN ('{wa}', '{other}');
            DELETE FROM hazem.conversations WHERE person_id IN (SELECT id FROM hazem.persons WHERE wa_id IN ('{wa}', '{other}'));
            DELETE FROM hazem.persons WHERE wa_id IN ('{wa}', '{other}');
            INSERT INTO hazem.persons (id, wa_id, name_normalized, full_name_provided) VALUES (gen_random_uuid(), '{wa}', 'أحمد محمد علي', true);
            INSERT INTO hazem.chatwoot_threads (wa_id, contact_id, source_id, conversation_id) VALUES ('{wa}', 1, 's-992', 992), ('{other}', 1, 's-993', 993);
            """);
        try
        {
            using var scope = _factory.Services.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<Office.Application.Chatwoot.IFollowUpStore>();

            var windows = await store.WindowsAsync([wa, other], Ct);
            Assert.Equal(last.AddHours(24).ToUnixTimeSeconds(), Assert.Single(windows, w => w.Key == wa).Value.ToUnixTimeSeconds());
            Assert.False(windows.ContainsKey(other)); // never wrote

            var thread = Assert.Single(await store.ThreadsAsync(Ct), t => t.WaId == wa);
            Assert.Equal((992L, (string?)null, (DateTimeOffset?)null, false), (thread.ConversationId, thread.Label, thread.Until, thread.OfficeHolds));
            var end = last.AddHours(24);
            await store.SaveWindowAsync(wa, Office.Application.Chatwoot.WindowLabel.Open, end, Ct);
            thread = Assert.Single(await store.ThreadsAsync(Ct), t => t.WaId == wa);
            Assert.Equal(Office.Application.Chatwoot.WindowLabel.Open, thread.Label);
            Assert.Equal(end.ToUnixTimeSeconds(), thread.Until!.Value.ToUnixTimeSeconds());

            // v1.120: the office holds him (B-12's human_handoff): the window's notes go to the staff
            await db.ExecAsync($"""
                INSERT INTO hazem.conversations (id, person_id, state)
                SELECT gen_random_uuid(), id, 'human_handoff' FROM hazem.persons WHERE wa_id = '{wa}'
                """);
            Assert.True(Assert.Single(await store.ThreadsAsync(Ct), t => t.WaId == wa).OfficeHolds);
            Assert.False(Assert.Single(await store.ThreadsAsync(Ct), t => t.WaId == other).OfficeHolds);

            var facts = await store.FactsAsync(wa, Ct);
            Assert.Equal(("أحمد", Office.Application.Chatwoot.FollowUpFacts.Fallback), (facts.Name, facts.Topic()));
            Assert.Null((await store.FactsAsync(other, Ct)).Name);

            Assert.Null(await store.LastSentAsync(wa, Ct));
            await store.RecordAsync(wa, 992, 7, "sent", "office_follow_up", null, Ct);
            Assert.NotNull(await store.LastSentAsync(wa, Ct));
        }
        finally
        {
            await db.ExecAsync($"""
                DELETE FROM hazem.follow_ups WHERE wa_id IN ('{wa}', '{other}');
                DELETE FROM hazem.chatwoot_threads WHERE wa_id IN ('{wa}', '{other}');
                DELETE FROM hazem.conversations WHERE person_id IN (SELECT id FROM hazem.persons WHERE wa_id IN ('{wa}', '{other}'));
                DELETE FROM hazem.persons WHERE wa_id IN ('{wa}', '{other}');
                """);
        }
    }

    [Fact]
    public async Task Ready_check_is_healthy_when_the_schema_exists()
    {
        using var client = _factory.CreateClient();
        Assert.Equal("Healthy", await client.GetStringAsync("/health/ready", Ct));
    }
}
