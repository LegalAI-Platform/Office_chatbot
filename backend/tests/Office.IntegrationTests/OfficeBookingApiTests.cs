using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Office.Application.Panel;
using Office.Infrastructure.Booking;

namespace Office.IntegrationTests;

/// <summary>
/// 0078 (branch nehad): «حجز جديد» from the panel, through the real API and database. The office books for a client who
/// called or came in, at a time Hazem would offer, under the same lock; the person records how it was paid; the client is
/// told with the approved confirmation text. The clock stands at Thursday 19 November 2026, 12:00 Cairo.
/// </summary>
[Collection(nameof(HazemApiTests))]
public sealed class OfficeBookingApiTests(TestDatabase db) : IAsyncLifetime
{
    private const string Client = "201000000091";
    private const string Password = "a long test password 1";
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.FromHours(2));
    private static readonly DateTimeOffset Tomorrow5 = new(2026, 11, 20, 17, 0, 0, TimeSpan.FromHours(2));
    private ApiFactory _factory = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The same reset as Task08ApiTests (booking off, no office details): what the other classes expect.</summary>
    private const string Reset = """
        DELETE FROM hazem.payment_receipts; DELETE FROM hazem.payments; DELETE FROM hazem.appointment_reminders; DELETE FROM hazem.appointments;
        DELETE FROM hazem.booking_exceptions; DELETE FROM hazem.booking_changes; DELETE FROM hazem.booking_weekly_hours;
        INSERT INTO hazem.booking_weekly_hours (weekday, start_minute, end_minute) SELECT d, 600, 1440 FROM generate_series(0, 6) d;
        UPDATE hazem.settings SET value = CASE key
          WHEN 'booking.enabled' THEN 'false' WHEN 'booking.buffer_minutes' THEN '10' WHEN 'booking.min_notice_hours' THEN '2'
          WHEN 'booking.horizon_days' THEN '14' WHEN 'booking.slot_step_minutes' THEN '15' WHEN 'booking.offer_count' THEN '4'
          WHEN 'booking.hold_minutes' THEN '120' WHEN 'booking.hold_short_minutes' THEN '60'
          WHEN 'booking.hold_short_within_hours' THEN '6' WHEN 'booking.hold_gap_minutes' THEN '15'
          ELSE '' END
         WHERE key LIKE 'booking.%' OR key LIKE 'office.%';
        UPDATE hazem.settings SET value = 'false' WHERE key = 'booking.conflict_auto_message';
        TRUNCATE hazem.panel_audit; DELETE FROM hazem.panel_users;
        TRUNCATE hazem.turns, hazem.ai_usage, hazem.generated_replies, hazem.send_results, hazem.turn_replies, hazem.classifications, hazem.panel_alerts, hazem.panel_alert_reads, hazem.staff_tasks, hazem.list_entries;
        DELETE FROM hazem.staff; DELETE FROM hazem.intakes; DELETE FROM hazem.conversations; DELETE FROM hazem.persons;
        """;

    private const string Clean = """
        DELETE FROM hazem.payment_receipts; DELETE FROM hazem.payments; DELETE FROM hazem.appointment_reminders; DELETE FROM hazem.appointments;
        DELETE FROM hazem.booking_exceptions; DELETE FROM hazem.booking_changes; DELETE FROM hazem.booking_weekly_hours;
        INSERT INTO hazem.booking_weekly_hours (weekday, start_minute, end_minute) SELECT d, 600, 1440 FROM generate_series(0, 6) d;
        UPDATE hazem.settings SET value = CASE key
          WHEN 'booking.enabled' THEN 'true' WHEN 'booking.buffer_minutes' THEN '10' WHEN 'booking.min_notice_hours' THEN '2'
          WHEN 'booking.horizon_days' THEN '14' WHEN 'booking.slot_step_minutes' THEN '15' WHEN 'booking.offer_count' THEN '4'
          WHEN 'booking.hold_minutes' THEN '120' WHEN 'booking.hold_short_minutes' THEN '60'
          WHEN 'booking.hold_short_within_hours' THEN '6' WHEN 'booking.hold_gap_minutes' THEN '15'
          WHEN 'booking.calendar_id' THEN 'lawyer@example.test' WHEN 'office.instapay' THEN 'office@instapay'
          WHEN 'office.wallet_number' THEN '01000000000' WHEN 'office.address' THEN '15 شارع التحرير، الدقي'
          WHEN 'office.map_url' THEN 'https://maps.example.test/office' WHEN 'office.phone' THEN '0233334444'
          ELSE '' END
         WHERE key LIKE 'booking.%' OR key LIKE 'office.%';
        UPDATE hazem.settings SET value = 'false' WHERE key = 'booking.conflict_auto_message';
        UPDATE hazem.approved_texts SET active = true WHERE source IN ('proposal TASK 08', 'proposal TASK 09') AND version = (SELECT max(m.version) FROM hazem.approved_texts m WHERE m.key = approved_texts.key);
        TRUNCATE hazem.panel_audit; DELETE FROM hazem.panel_users;
        TRUNCATE hazem.turns, hazem.ai_usage, hazem.generated_replies, hazem.send_results, hazem.turn_replies, hazem.classifications, hazem.panel_alerts, hazem.panel_alert_reads, hazem.staff_tasks, hazem.list_entries;
        DELETE FROM hazem.staff; DELETE FROM hazem.intakes; DELETE FROM hazem.conversations; DELETE FROM hazem.persons;
        """;

    public async ValueTask InitializeAsync()
    {
        await db.ExecAsync(Clean);
        await db.SetAsync("responder", "hazem");
        await db.SetAsync("hazem.recipients", Client);
        _factory = new ApiFactory(db, new FixedClock(Now));
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await db.ExecAsync(Reset);
        await db.SetAsync("hazem.recipients", "");
    }

    private async Task<HttpClient> SignIn(string name, string role, string? staff = null)
    {
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<PanelAccounts>().CreateAsync(null,
                new PanelAccounts.NewAccount(name, name, $"{name}@example.test", role, staff), Password, Ct);
        }

        var c = _factory.CreateClient();
        await Csrf(c);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/panel/auth/login", new { username = name, password = Password }, Ct)).StatusCode);
        await Csrf(c);
        return c;
    }

    private static async Task Csrf(HttpClient c)
    {
        var body = await c.GetFromJsonAsync<JsonNode>("/api/panel/auth/csrf", Ct);
        c.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        c.DefaultRequestHeaders.Add("X-CSRF-TOKEN", (string)body!["token"]!);
    }

    private async Task<int> Notices()
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<BookingNotices>().RunAsync(Ct);
    }

    private static Task<HttpResponseMessage> Book(HttpClient c, object body) => c.PostAsJsonAsync("/api/panel/booking/appointments", body, Ct);

    private static async Task<string?> Error(HttpResponseMessage r) => (string?)(await r.Content.ReadFromJsonAsync<JsonNode>(Ct))!["error"];

    /// <summary>The client wrote on WhatsApp an hour ago: the office may still write to him freely (24 hours, P5).</summary>
    private Task WroteRecently(string waId) => db.ExecAsync($"""
        INSERT INTO hazem.turns (turn_id, wa_id, messages, status, responder, created_at)
        VALUES ('wt:recent-{waId}', '{waId}', '[]', 'processed', 'hazem', '2026-11-19 11:00+02')
        """);

    [Fact]
    public async Task The_office_books_a_consultation_paid_by_transfer_and_the_client_gets_the_approved_confirmation()
    {
        await WroteRecently(Client);
        var staff = await SignIn("yasmin", Permissions.Staff, "ياسمين");
        var r = await Book(staff, new { phone = "01000000091", name = "محمد أحمد علي", service = "consultation_phone_video", start = Tomorrow5,
            call_app = "facetime", matter = "rent", paid = "instapay", tell = true });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var body = (await r.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        var id = (Guid)body["id"]!;
        Assert.True((bool)body["told"]!);

        // confirmed, on the lawyer's calendar's way, booked by yasmin; the transfer verified by her (B-05: a person saw it), with
        // its time as the payment's time (the refund within 24 hours and the credit count from it)
        Assert.Equal("confirmed|create|facetime|rent|500", await db.ScalarAsync<string>(
            $"SELECT state || '|' || calendar_state || '|' || call_app || '|' || matter_type || '|' || amount FROM hazem.appointments WHERE id = '{id}'"));
        Assert.Equal("yasmin", await db.ScalarAsync<string>(
            $"SELECT u.username FROM hazem.appointments a JOIN hazem.panel_users u ON u.id = a.booked_by WHERE a.id = '{id}'"));
        Assert.Equal("verified|500|instapay|yasmin|pending|payment_verified|true", await db.ScalarAsync<string>($"""
            SELECT p.state || '|' || p.amount_received || '|' || p.paid_via || '|' || u.username || '|' || p.client_notice || '|' || p.notice_kind
                   || '|' || (p.proof_at IS NOT NULL)::text
              FROM hazem.payments p JOIN hazem.panel_users u ON u.id = p.reviewed_by WHERE p.appointment_id = '{id}'
            """));
        Assert.Equal("محمد أحمد علي|direct", await db.ScalarAsync<string>($"SELECT name_raw || '|' || source FROM hazem.persons WHERE wa_id = '{Client}'"));
        Assert.Equal("appointment.booked_by_office", await db.ScalarAsync<string>("SELECT string_agg(action, '|') FROM hazem.panel_audit WHERE action LIKE 'appointment.%'"));

        // «المواعيد» shows who booked it and how it was paid
        var day = (await staff.GetFromJsonAsync<JsonArray>("/api/panel/booking/appointments?from=2026-11-20&to=2026-11-20", Ct))!;
        var shown = Assert.Single(day)!;
        Assert.Equal(("yasmin", "instapay", "verified"), ((string?)shown["booked_by"], (string?)shown["paid_via"], (string?)shown["payment"]));

        // the worker tells him with the approved text, once
        var sends = _factory.N8n.Requests.Count;
        Assert.Equal(1, await Notices());
        var told = (string)JsonNode.Parse(Assert.Single(_factory.N8n.Requests.Skip(sends)).Body)!["text"]!;
        Assert.StartsWith("تم تأكيد الاستشارة بكرة الساعة", told);
        Assert.EndsWith("FaceTime على نفس الرقم ده.", told);
        Assert.Equal(0, await Notices());
    }

    [Fact]
    public async Task Only_a_transfer_never_cash_and_no_confirmation_outside_whatsapp_s_24_hours()
    {
        var staff = await SignIn("yasmin", Permissions.Staff, "ياسمين");
        // B-05: «مفيش كاش», and nothing confirmed without the money
        foreach (var paid in new[] { "cash", "later", "" })
        {
            var refused = await Book(staff, new { phone = Client, name = "محمد", service = "consultation_office", start = Tomorrow5, paid, tell = false });
            Assert.Equal((HttpStatusCode.BadRequest, "invalid"), (refused.StatusCode, await Error(refused)));
        }

        // he never wrote on WhatsApp (he phoned): the booking is made, the confirmation is not tried (it would only fail)
        var r = await Book(staff, new { phone = Client, name = "محمد", service = "consultation_office", start = Tomorrow5, paid = "wallet", tell = true });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        Assert.False((bool)(await r.Content.ReadFromJsonAsync<JsonNode>(Ct))!["told"]!);
        Assert.Null(await db.ScalarAsync<string>("SELECT client_notice FROM hazem.payments"));
        Assert.Equal(0, await Notices());
        Assert.Equal("outside_24h", await db.ScalarAsync<string>("SELECT detail->>'tell' FROM hazem.panel_audit WHERE action = 'appointment.booked_by_office'"));
    }

    [Fact]
    public async Task Only_a_free_time_never_twice_and_the_request_is_checked()
    {
        var staff = await SignIn("yasmin", Permissions.Staff, "ياسمين");
        Assert.Equal(HttpStatusCode.Created, (await Book(staff, new { phone = Client, name = "محمد", service = "consultation_phone_video",
            start = Tomorrow5, paid = "instapay", tell = false })).StatusCode);

        // another client within the first one's time and buffer: not one of the free times any more
        var other = await Book(staff, new { phone = "01000000092", name = "سارة", service = "consultation_office", start = Tomorrow5.AddMinutes(15),
            paid = "instapay", tell = false });
        Assert.Equal((HttpStatusCode.Conflict, "not_free"), (other.StatusCode, await Error(other)));
        // the same client, the same service again: one open booking per service (B-08)
        var again = await Book(staff, new { phone = Client, service = "consultation_phone_video", start = Tomorrow5.AddHours(2), paid = "instapay", tell = false });
        Assert.Equal((HttpStatusCode.Conflict, "already_booked"), (again.StatusCode, await Error(again)));
        // a time Hazem would not offer (not on the 15 minutes' step, or before the notice)
        var odd = await Book(staff, new { phone = "01000000093", name = "منى", service = "consultation_office", start = Tomorrow5.AddHours(3).AddMinutes(7), paid = "wallet", tell = false });
        Assert.Equal((HttpStatusCode.Conflict, "not_free"), (odd.StatusCode, await Error(odd)));
        var soon = await Book(staff, new { phone = "01000000093", name = "منى", service = "consultation_office", start = Now.AddMinutes(30), paid = "wallet", tell = false });
        Assert.Equal((HttpStatusCode.Conflict, "not_free"), (soon.StatusCode, await Error(soon)));

        // the request itself
        var badPhone = await Book(staff, new { phone = "12", name = "منى", service = "consultation_office", start = Tomorrow5.AddHours(3), paid = "wallet" });
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_phone"), (badPhone.StatusCode, await Error(badPhone)));
        var noName = await Book(staff, new { phone = "01000000094", service = "consultation_office", start = Tomorrow5.AddHours(3), paid = "wallet" });
        Assert.Equal((HttpStatusCode.BadRequest, "name_required"), (noName.StatusCode, await Error(noName)));
        // the urgent call and the Urfi keep their own ways
        var urgent = await Book(staff, new { phone = "01000000094", name = "منى", service = "consultation_urgent", start = Tomorrow5.AddHours(3), paid = "wallet" });
        Assert.Equal((HttpStatusCode.BadRequest, "invalid"), (urgent.StatusCode, await Error(urgent)));

        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM hazem.appointments"));
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM hazem.persons"));
    }

    [Fact]
    public async Task A_panel_booking_the_office_cancels_is_paid_money_offers_another_time_or_the_full_refund_and_no_late_confirmation()
    {
        await WroteRecently(Client);
        var staff = await SignIn("yasmin", Permissions.Staff, "ياسمين");
        var r = await Book(staff, new { phone = Client, name = "محمد", service = "consultation_office", start = Tomorrow5, paid = "instapay", tell = true });
        var id = (Guid)(await r.Content.ReadFromJsonAsync<JsonNode>(Ct))!["id"]!;
        // cancelled before the worker's round: the confirmation is never sent after it
        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsJsonAsync($"/api/panel/booking/appointments/{id}/cancel", new { }, Ct)).StatusCode);
        var sends = _factory.N8n.Requests.Count;
        await Notices();
        var texts = _factory.N8n.Requests.Skip(sends).Select(q => JsonNode.Parse(q.Body)!).ToList();
        Assert.DoesNotContain(texts, t => ((string?)t["text"] ?? "").StartsWith("تم تأكيد", StringComparison.Ordinal));
        // B-22: the money came (the transfer the office saw), so the choices end with «استرداد كامل»
        var cancelled = Assert.Single(texts);
        Assert.Equal("send_interactive", (string?)cancelled["type"]);
        Assert.StartsWith("bk:f:", (string?)cancelled["interactive"]!["choices"]!.AsArray()[^1]!["id"]);
        Assert.Null(await db.ScalarAsync<string>($"SELECT client_notice FROM hazem.payments WHERE appointment_id = '{id}'"));
    }

    [Fact]
    public async Task Booking_from_the_panel_needs_the_payments_permission_too()
    {
        // a lawyer has schedule.manage and payments.verify; nobody without payments.verify may book (it verifies a payment)
        Assert.Contains(Permissions.PaymentsVerify, Permissions.Of(Permissions.Staff));
        var anonymous = _factory.CreateClient();
        await Csrf(anonymous);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Book(anonymous, new { phone = Client, name = "محمد", service = "consultation_office",
            start = Tomorrow5, paid = "instapay" })).StatusCode);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM hazem.appointments"));
    }

}
