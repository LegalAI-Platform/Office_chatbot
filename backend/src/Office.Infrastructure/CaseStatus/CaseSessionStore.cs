using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Office.Application.CaseStatus;
using Office.Infrastructure.Persistence;

namespace Office.Infrastructure.CaseStatus;

/// <summary>v1.121 (B-04.1): hazem.case_status_sessions, one row per sender (migration 0093).</summary>
public sealed class CaseSessionStore(HazemDbContext db) : ICaseSessionStore
{
    // read by the context's snake_case names (as FollowUpStore: a PascalCase alias is not found)
    private sealed record Row(string WaId, string Step, bool Linked, string? Token, DateTimeOffset? TokenUntil, string? Cases, int Asked,
        DateTimeOffset UpdatedAt, string? ItemsTold, string? HearingTold, string? FirstAsk);

    // v1.122: what he asked first, by the AI's code («one_hearing»), as hazem.case_status_sessions.first_ask (jsonb)
    private sealed record Ask(string Field, string? Words, int? Back, int? Order);

    private static CaseAsk? Read(string? json) =>
        json is null || JsonSerializer.Deserialize<Ask>(json) is not { } a || CaseFields.From(a.Field) is not { } f ? null : new CaseAsk(f, a.Words, a.Back, a.Order);

    private static string? Write(CaseAsk? a) =>
        a is null ? null : JsonSerializer.Serialize(new Ask(CaseFields.Code(a.Field), a.Words is { Length: > 500 } w ? w[..500] : a.Words, a.Back, a.Order));

    public async Task<CaseSession?> LoadAsync(string waId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT wa_id, step, linked, token, token_until, cases::text AS cases, asked, updated_at, items_told, hearing_told, first_ask::text AS first_ask
              FROM hazem.case_status_sessions WHERE wa_id = {waId}
            """).FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        return new CaseSession(row.WaId, Enum.TryParse<CaseStep>(row.Step, true, out var step) ? step : CaseStep.None, row.Linked,
            row.Token, row.TokenUntil, row.Cases is null ? null : JsonSerializer.Deserialize<List<WatheqCase>>(row.Cases), row.Asked,
            row.UpdatedAt, CaseFields.Parse(row.ItemsTold), row.HearingTold, Read(row.FirstAsk));
    }

    public Task SaveAsync(CaseSession s, CancellationToken ct)
    {
        var step = s.Step.ToString().ToLowerInvariant();
        var cases = s.Cases is null ? null : JsonSerializer.Serialize(s.Cases);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO hazem.case_status_sessions (wa_id, step, linked, token, token_until, cases, asked, updated_at, items_told,
              hearing_told, first_ask)
            VALUES ({s.WaId}, {step}, {s.Linked}, {s.Token}, {s.TokenUntil}, CAST({cases} AS jsonb), {s.Asked}, {s.UpdatedAt}, {CaseFields.Join(s.ItemsTold)},
              {s.HearingTold}, CAST({Write(s.FirstAsk)} AS jsonb))
            ON CONFLICT (wa_id) DO UPDATE SET step = EXCLUDED.step, linked = EXCLUDED.linked, token = EXCLUDED.token,
              token_until = EXCLUDED.token_until, cases = EXCLUDED.cases, asked = EXCLUDED.asked, updated_at = EXCLUDED.updated_at,
              items_told = EXCLUDED.items_told, hearing_told = EXCLUDED.hearing_told, first_ask = EXCLUDED.first_ask
            """, ct);
    }
}
