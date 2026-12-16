using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Office.Application.Texts;

namespace Office.Application.CaseStatus;

/// <summary>v1.122: one held hearing of a case, as Watheq sends it in «hearings» (never the office's notes, never who won).</summary>
public sealed record HeldHearing(
    [property: JsonPropertyName("date")] string? Date,
    [property: JsonPropertyName("decision")] string? Decision,
    [property: JsonPropertyName("decision_text")] string? DecisionText);

/// <summary>
/// v1.122 (the owner: «اعمل الصح»): the approved texts for a past hearing and the list of hearings. They are not in
/// <see cref="CaseTexts.All"/>: without them the case answer runs as before, and a question about the hearings goes the usual way.
/// </summary>
public static class HearingTexts
{
    public const string One = "case_status_h_one";
    public const string ListTitle = "case_status_h_title";
    public const string ListLine = "case_status_h_line";
    public const string ListMore = "case_status_h_more";
    public const string ListFooter = "case_status_h_footer";
    public const string Adjourned = "case_status_h_adjourned";
    public const string Reserved = "case_status_h_reserved";
    public const string Expert = "case_status_h_expert";
    public const string Reopened = "case_status_h_reopened";
    public const string Transferred = "case_status_h_transferred";
    public const string Judgment = "case_status_h_judgment";
    public const string StruckOff = "case_status_h_struck_off";
    public const string Stayed = "case_status_h_stayed";
    public const string Other = "case_status_h_other";

    public static IReadOnlyList<string> All { get; } =
        [One, ListTitle, ListLine, ListMore, ListFooter, Adjourned, Reserved, Expert, Reopened, Transferred, Judgment, StruckOff, Stayed, Other];

    public static bool On(IReadOnlyDictionary<string, ApprovedText> texts) =>
        All.All(k => texts.TryGetValue(k, out var t) && t.Active) && texts.TryGetValue(CaseTexts.SuggestLawyer, out var l) && l.Active;

    /// <summary>The decision in a few words («اتأجلت»); a code Hazem does not know: «اتسجّل فيها قرار».</summary>
    public static string Short(string? decision) => decision switch
    {
        "adjourned" => Adjourned,
        "reserved_for_judgment" => Reserved,
        "referred_to_expert" => Expert,
        "reopened_for_pleading" => Reopened,
        "transferred" => Transferred,
        "judgment" => Judgment,
        "struck_off" => StruckOff,
        "stayed" => Stayed,
        _ => Other,
    };
}

/// <summary>v1.122: the hearing he names, and the hearings said, from Watheq's «hearings» only.</summary>
public static partial class CaseHearings
{
    /// <summary>A hearing of one of his cases: the case, the hearing, and whether it is the case's last held one.</summary>
    public sealed record Found(WatheqCase Case, HeldHearing Hearing, bool IsLast);

    private static IReadOnlyList<HeldHearing> Held(WatheqCase c) =>
        c.Hearings is { } h ? [.. h.Where(x => CaseReply.Date(x.Date) is not null).OrderBy(x => x.Date, StringComparer.Ordinal)] : [];

    /// <summary>
    /// The one hearing he names, else null (the office answers): a date in his words («12/12»، «12/12/2026») that one held hearing
    /// of his cases has, and only one; else, with one case only, the AI's count: <paramref name="order"/> from the first («أول
    /// جلسة» = 1), or <paramref name="back"/> before the hearing he was told last (<paramref name="told"/>, else the last held one).
    /// </summary>
    public static Found? Find(IReadOnlyList<WatheqCase> cases, string? words, int? back, int? order, string? told)
    {
        var all = cases.SelectMany(c => Held(c).Select((h, i) => (c, h, i, n: Held(c).Count))).ToList();
        if (all.Count == 0)
        {
            return null;
        }

        var days = Days(words);
        if (days.Count > 0)
        {
            var hits = all.Where(x => DateOnly.TryParseExact(x.h.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                                      && days.Any(s => s.Day == d.Day && s.Month == d.Month && (s.Year is null || s.Year == d.Year))).ToList();
            return hits.Count == 1 ? new Found(hits[0].c, hits[0].h, hits[0].i == hits[0].n - 1) : null;
        }

        var withHearings = cases.Where(c => Held(c).Count > 0).ToList();
        if (withHearings.Count != 1)
        {
            return null;
        }

        var c1 = withHearings[0];
        var list = Held(c1);
        int? at = null;
        if (order is >= 1)
        {
            at = order - 1;
        }
        else if (back is >= 1)
        {
            var from = told is null ? -1 : list.ToList().FindIndex(h => h.Date == told);
            at = (from < 0 ? list.Count - 1 : from) - back;
        }

        return at is { } k && k >= 0 && k < list.Count ? new Found(c1, list[k], k == list.Count - 1) : null;
    }

    /// <summary>A past hearing: the case's title, «جلسة يوم …: اتأجلت», the office's text for him, and after a judgment the lawyer.</summary>
    public static string RenderOne(Found f, IReadOnlyDictionary<string, ApprovedText> texts)
    {
        var h = f.Hearing;
        var lines = new List<string?>
        {
            CaseReply.Title(f.Case, texts),
            CaseReply.Line(texts, HearingTexts.One,
                [("date", CaseReply.Date(h.Date)), ("decision", texts[HearingTexts.Short(h.Decision)].Text)]),
        };
        if (!string.IsNullOrWhiteSpace(h.DecisionText))
        {
            lines.Add(CaseReply.Clean(h.DecisionText));
        }

        if (h.Decision == "judgment")
        {
            lines.Add(texts[CaseTexts.SuggestLawyer].Text);
        }

        return string.Join("\n", lines.Where(l => !string.IsNullOrWhiteSpace(l)));
    }

    /// <summary>A case's hearings, one line each («• الأحد 1/11/2026: اتأجلت»), under its title; null when Watheq sent none.</summary>
    public static string? RenderList(WatheqCase c, IReadOnlyDictionary<string, ApprovedText> texts)
    {
        var list = Held(c);
        if (list.Count == 0)
        {
            return null;
        }

        var lines = new List<string?> { CaseReply.Title(c, texts), texts[HearingTexts.ListTitle].Text };
        lines.AddRange(list.Select(h => CaseReply.Line(texts, HearingTexts.ListLine,
            [("date", CaseReply.Date(h.Date)), ("decision", texts[HearingTexts.Short(h.Decision)].Text)])));
        if (c.HearingsTotal is { } total && total > list.Count)
        {
            lines.Add(CaseReply.Line(texts, HearingTexts.ListMore, [("count", list.Count.ToString(CultureInfo.InvariantCulture))]));
        }

        return string.Join("\n", lines.Where(l => !string.IsNullOrWhiteSpace(l)));
    }

    public static bool HasJudgment(WatheqCase c) => Held(c).Any(h => h.Decision == "judgment");

    private sealed record DayNamed(int Day, int Month, int? Year);

    /// <summary>The days in his words: «12/12»، «12-12-2026»، «2026-12-12»، Arabic digits too. Never a phone or a case number.</summary>
    private static List<DayNamed> Days(string? words)
    {
        var found = new List<DayNamed>();
        if (string.IsNullOrWhiteSpace(words))
        {
            return found;
        }

        foreach (Match m in DayRx().Matches(CaseInput.Latin(words)))
        {
            var g = m.Groups;
            var (day, month, year) = g["y1"].Success
                ? (int.Parse(g["d1"].Value, CultureInfo.InvariantCulture), int.Parse(g["m1"].Value, CultureInfo.InvariantCulture),
                    (int?)int.Parse(g["y1"].Value, CultureInfo.InvariantCulture))
                : (int.Parse(g["d"].Value, CultureInfo.InvariantCulture), int.Parse(g["m"].Value, CultureInfo.InvariantCulture),
                    g["y"].Success ? int.Parse(g["y"].Value, CultureInfo.InvariantCulture) : null);
            if (year is < 100)
            {
                year += 2000;
            }

            if (day is >= 1 and <= 31 && month is >= 1 and <= 12)
            {
                found.Add(new DayNamed(day, month, year));
            }
        }

        return found;
    }

    // «2026-12-12» (year first), or «12/12» with an optional year («12/12/2026»، «12-12-26»)
    [GeneratedRegex(@"(?<!\d)(?:(?<y1>\d{4})\s*[/\-.]\s*(?<m1>\d{1,2})\s*[/\-.]\s*(?<d1>\d{1,2})|(?<d>\d{1,2})\s*[/\-.]\s*(?<m>\d{1,2})(?:\s*[/\-.]\s*(?<y>\d{4}|\d{2}))?)(?![\d/\-.])")]
    private static partial Regex DayRx();
}
