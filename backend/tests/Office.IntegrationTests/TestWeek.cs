namespace Office.IntegrationTests;

/// <summary>
/// The week the booking tests play in. They were written for Wednesday 2026-11-18 … Monday 2026-11-23 (Cairo), but the
/// database's own clock (now() in its SQL rules: a hold's end, a receipt's review, a price that runs out) is the real one: once
/// that week passed (2026-12), every appointment there was in the past for the database and 16 tests failed on every PR. Each
/// day of that week now maps to the same weekday of the coming week (its Wednesday 1 to 7 days from today, as close as when the
/// tests were written, so no booking horizon is crossed), so the tests read the same and never age.
/// <c>TestWeek.At(18, 12)</c> is «Wednesday 12:00» as <c>new DateTimeOffset(2026, 11, 18, 12, 0, 0, +2)</c> was.
/// </summary>
public static class TestWeek
{
    private static TimeZoneInfo Cairo => Office.Domain.Tasks.OfficeHours.Cairo; // the app's own (works on Windows and Linux)

    /// <summary>The Wednesday that stands for 2026-11-18: the first Wednesday after today (Cairo), 1 to 7 days ahead.</summary>
    public static DateOnly Wednesday { get; } = First();

    private static DateOnly First()
    {
        var tomorrow = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Cairo).DateTime).AddDays(1);
        return tomorrow.AddDays(((int)DayOfWeek.Wednesday - (int)tomorrow.DayOfWeek + 7) % 7);
    }

    /// <summary>The day that stands for 2026-11-<paramref name="novemberDay"/>.</summary>
    public static DateOnly Day(int novemberDay) => Wednesday.AddDays(novemberDay - 18);

    /// <summary>That day at <paramref name="hour"/>:<paramref name="minute"/> in Cairo.</summary>
    public static DateTimeOffset At(int novemberDay, int hour, int minute = 0)
    {
        var local = Day(novemberDay).ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, Cairo.GetUtcOffset(local));
    }

    /// <summary>«2026-11-20» as the panel's API takes a day.</summary>
    public static string Iso(int novemberDay) => Day(novemberDay).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>«2026-11-20 12:00+02» as a SQL timestamptz literal, with Cairo's offset that day.</summary>
    public static string Sql(int novemberDay, int hour, int minute = 0)
    {
        var at = At(novemberDay, hour, minute);
        var offset = at.Offset;
        return $"{Iso(novemberDay)} {hour:00}:{minute:00}{(offset < TimeSpan.Zero ? "-" : "+")}{offset:hh\\:mm}";
    }
}
