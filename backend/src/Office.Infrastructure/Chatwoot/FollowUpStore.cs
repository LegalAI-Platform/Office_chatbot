using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Office.Application.Booking;
using Office.Application.Chatwoot;
using Office.Application.Conversations;
using Office.Application.Services;
using Office.Infrastructure.Booking;
using Office.Infrastructure.Persistence;

namespace Office.Infrastructure.Chatwoot;

/// <summary>DECISIONS v1.119 (TASK 22): the follow-up's records, the clients' windows (app.wa_window_until) and the labels shown.</summary>
public sealed class FollowUpStore(HazemDbContext db, BookingStore booking, TimeProvider clock) : IFollowUpStore
{
    // The rows are read by the context's snake_case names (wa_id, conversation_id …), as ChatwootStore reads its own: a PascalCase
    // alias is not found («The required column 'conversation_id' was not present», the labels worker on 2026-12-09).
    private sealed record WindowRow(string WaId, DateTimeOffset Until);

    private sealed record FactsRow(string? OfficeName, string? Name, bool FullName, string? ServiceKind, bool Urf, bool Appointment);

    private sealed record ThreadRow(string WaId, long ConversationId, string? WindowLabel, DateTimeOffset? WindowUntil, bool OfficeHolds);

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> WindowsAsync(IReadOnlyCollection<string> waIds, CancellationToken ct)
    {
        var result = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var chunk in waIds.Distinct().Chunk(500))
        {
            var rows = await db.Database.SqlQuery<WindowRow>($"""
                SELECT wa_id, until FROM app.wa_window_until({chunk})
                """).ToListAsync(ct);
            foreach (var r in rows)
            {
                result[r.WaId] = r.Until;
            }
        }

        return result;
    }

    public async Task<DateTimeOffset?> LastSentAsync(string waId, CancellationToken ct) =>
        await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT max(asked_at) AS "Value" FROM hazem.follow_ups WHERE wa_id = {waId} AND outcome = 'sent'
            """).SingleAsync(ct);

    /// <summary>
    /// {{1}}: the name the office wrote for him, else the name he gave in full (never a word taken at the name step that may
    /// not be a name: the chat review of 2026-11-20/29 found «وي دفعت» kept as one). {{2}}: what the office has open for him.
    /// </summary>
    public async Task<FollowUpFacts> FactsAsync(string waId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<FactsRow>($"""
            SELECT p.office_name, p.name_normalized AS name, COALESCE(p.full_name_provided, false) AS full_name,
                   (SELECT o.kind FROM hazem.service_orders o WHERE o.person_id = p.id AND o.state NOT IN ('delivered', 'closed')
                     ORDER BY o.created_at DESC LIMIT 1) AS service_kind,
                   EXISTS (SELECT 1 FROM hazem.urf_cases u WHERE u.person_id = p.id
                            AND u.state IN ('collecting', 'documents_pending', 'booked')) AS urf,
                   EXISTS (SELECT 1 FROM hazem.appointments a WHERE a.person_id = p.id
                            AND a.state IN ({AppointmentInfo.PendingPayment}, {AppointmentInfo.Confirmed})
                            AND a.ends_at > now() - interval '7 days') AS appointment
              FROM hazem.persons p WHERE p.wa_id = {waId}
            """).FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return new FollowUpFacts(null, null, false, false, null);
        }

        var name = !string.IsNullOrWhiteSpace(row.OfficeName) ? First(row.OfficeName) : row.FullName ? First(row.Name) : null;
        return new FollowUpFacts(name, ServiceKind.ByCode(row.ServiceKind)?.Name, row.Urf, row.Appointment, null);
    }

    private static string? First(string? name) =>
        name?.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() is { Length: >= 2 } f ? f : null;

    public Task RecordAsync(string waId, long conversationId, long? byUser, string outcome, string? template, string? error,
        CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO hazem.follow_ups (wa_id, conversation_id, by_user, asked_at, outcome, template, error_code)
            VALUES ({waId}, {conversationId}, {byUser}, {clock.GetUtcNow()}, {outcome}, {template}, {error})
            """, ct);

    public async Task CallTaskAsync(string waId, string key, CancellationToken ct)
    {
        if (await db.Persons.AsNoTracking().Where(p => p.WaId == waId).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) is { } person)
        {
            await booking.AddTaskAsync(person, key, PendingTask.FollowUpFailed, await OfficeDue.AtAsync(db, clock.GetUtcNow(), ct), ct);
        }
    }

    /// <summary>
    /// Every Chatwoot thread with what it shows now, and (v1.120) whether the office holds the client: his conversation is in
    /// human_handoff (B-12), so the window's notes go to the staff who answer him.
    /// </summary>
    public async Task<IReadOnlyList<WindowThread>> ThreadsAsync(CancellationToken ct) =>
        (await db.Database.SqlQuery<ThreadRow>($"""
            SELECT t.wa_id, t.conversation_id, t.window_label, t.window_until,
                   EXISTS (SELECT 1 FROM hazem.persons p JOIN hazem.conversations c ON c.person_id = p.id
                            WHERE p.wa_id = t.wa_id AND c.state = 'human_handoff') AS office_holds
              FROM hazem.chatwoot_threads t
            """).ToListAsync(ct)).Select(r => new WindowThread(r.WaId, r.ConversationId, r.WindowLabel, r.WindowUntil, r.OfficeHolds)).ToList();

    public Task SaveWindowAsync(string waId, string label, DateTimeOffset? until, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE hazem.chatwoot_threads SET window_label = {label}, window_until = {until?.ToUniversalTime()} WHERE wa_id = {waId}", ct);
}

/// <summary>
/// v1.119 (TASK 22 2.3): every minute, each Chatwoot conversation's WhatsApp-window label (Chatwoot is called only for a label
/// that changed, so a client who writes again turns green within a minute). Off without Chatwoot.
/// </summary>
public sealed class WindowLabelsWorker(IServiceScopeFactory scopes, IOptions<ChatwootOptions> options, ILogger<WindowLabelsWorker> log)
    : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!options.Value.RunWorker || !options.Value.Enabled)
        {
            return;
        }

        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var changed = await scope.ServiceProvider.GetRequiredService<FollowUps>().RefreshLabelsAsync(stop);
                if (changed > 0)
                {
                    log.LogInformation("Chatwoot: {Count} window label(s) changed", changed);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning("Chatwoot window labels failed: {Kind}: {Message}", e.GetType().Name, e.Message);
            }

            try
            {
                await Task.Delay(Every, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
