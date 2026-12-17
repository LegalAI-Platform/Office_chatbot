using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Office.Application.Booking;
using Office.Application.Costs;
using Office.Application.Responders;
using Office.Application.Texts;
using Office.Application.Turns;

namespace Office.Application.CaseStatus;

// DECISIONS v1.121 (B-04.1): «قضيتي وصلت لإيه». The client proves who he is (the last 4 digits of his national ID; a username sender
// also the phone number the office has, the first time only), and Hazem tells him where his case stands from Watheq, the office's
// case system. Every word is an approved text filled with Watheq's values; the AI never writes the answer. Its one part: a decision
// of kind «أخرى» said in plain words, sent with no number and no date (placeholders), and held to them by code.

/// <summary>A case as Watheq gives it (GET /cases, POST /verify), most recently active first.</summary>
public sealed record WatheqCase(
    [property: JsonPropertyName("case_id")] string CaseId,
    [property: JsonPropertyName("file_number")] string? FileNumber,
    [property: JsonPropertyName("case_number")] string? CaseNumber,
    [property: JsonPropertyName("court")] string? Court,
    [property: JsonPropertyName("last_hearing")] LastHearing? LastHearing,
    [property: JsonPropertyName("awaiting_decision")] AwaitingDecision? AwaitingDecision,
    [property: JsonPropertyName("next_hearing")] NextHearing? NextHearing,
    // v1.122 (the owner: «حصل ايه في جلسة 12/12؟»): every held hearing, oldest first (Watheq sends the last 30), and how many in all
    [property: JsonPropertyName("hearings")] IReadOnlyList<HeldHearing>? Hearings = null,
    [property: JsonPropertyName("hearings_total")] int? HearingsTotal = null);

public sealed record LastHearing(
    [property: JsonPropertyName("date")] string? Date,
    [property: JsonPropertyName("decision")] string? Decision,
    [property: JsonPropertyName("decision_text")] string? DecisionText,
    [property: JsonPropertyName("suggest_lawyer")] bool SuggestLawyer);

public sealed record AwaitingDecision([property: JsonPropertyName("date")] string? Date);

public sealed record NextHearing(
    [property: JsonPropertyName("date")] string? Date,
    [property: JsonPropertyName("time")] string? Time,
    [property: JsonPropertyName("requirements")] string? Requirements);

/// <summary>What Watheq answered (its error codes as cases; anything else is <see cref="Unavailable"/>).</summary>
public abstract record WatheqAnswer
{
    public sealed record Cases(string? Token, int ExpiresIn, IReadOnlyList<WatheqCase> List) : WatheqAnswer;

    /// <summary>403 no_match.</summary>
    public sealed record NoMatch(int AttemptsLeft) : WatheqAnswer;

    /// <summary>423 locked: three wrong answers.</summary>
    public sealed record Locked(int RetryAfterMinutes) : WatheqAnswer;

    /// <summary>409 ambiguous: more than one client fits.</summary>
    public sealed record Ambiguous : WatheqAnswer;

    /// <summary>401 expired: the token ran out (verify again).</summary>
    public sealed record Expired : WatheqAnswer;

    /// <summary>A setup problem (bad_key, no key, not reachable): the client is never told the details.</summary>
    public sealed record Unavailable(string Reason) : WatheqAnswer;
}

/// <summary>Watheq's API for Hazem (/api/integrations/hazem). Never throws: a failure is <see cref="WatheqAnswer.Unavailable"/>.</summary>
public interface IWatheqClient
{
    Task<WatheqAnswer> VerifyAsync(string waId, string last4, string? phone, CancellationToken ct);

    Task<WatheqAnswer> CasesAsync(string token, CancellationToken ct);

    /// <summary>
    /// Set up, answering, and taking Hazem's key: asked before the client is asked for his digits, so he never gives them for
    /// nothing (the review of 2026-12-15). Never throws: anything wrong is false.
    /// </summary>
    Task<bool> ReadyAsync(CancellationToken ct);
}

public enum CaseStep
{
    None,
    AskLast4,
    AskPhone,
    PickCase,

    /// <summary>
    /// v1.122 (Ahmed Amin's test on the server: «ايه ده ازاي حصل كده» and his complaint after it each got his case again): his
    /// cases were just told (or that he has none). For <see cref="CaseStatusDesk.SessionLife"/> his words about them are another
    /// message (B-04, the office), never the same answer again; the button «📁 أنا موكل حالي» still tells them again.
    /// </summary>
    Told,
}

/// <summary>
/// v1.122 (the owner: «الحاجات اللي ينفع تتقال له… حل عام»): the one item of his own case he asks about after it was told
/// (the AI's case_field), answered by its own lines of the approved texts from the cases just told: no new text, no AI.
/// </summary>
public enum CaseField
{
    Court,
    CaseNumber,
    NextHearing,
    Requirements,
    LastDecision,

    /// <summary>v1.122: one hearing of his case he names (by its date, «اللي قبلها», «أول جلسة»).</summary>
    OneHearing,

    /// <summary>v1.122: every hearing of his case («عايز اعرف كل الجلسات»).</summary>
    AllHearings,
}

public static class CaseFields
{
    /// <summary>The AI's case_field («next_hearing»…); null for null or a value outside the list.</summary>
    public static CaseField? From(string? code) => code switch
    {
        "court" => CaseField.Court,
        "case_number" => CaseField.CaseNumber,
        "next_hearing" => CaseField.NextHearing,
        "requirements" => CaseField.Requirements,
        "last_decision" => CaseField.LastDecision,
        "one_hearing" => CaseField.OneHearing,
        "all_hearings" => CaseField.AllHearings,
        _ => null,
    };

    /// <summary>The AI's code for an item («next_hearing»), as <see cref="From"/> reads it.</summary>
    public static string Code(CaseField field) => field switch
    {
        CaseField.CaseNumber => "case_number",
        CaseField.NextHearing => "next_hearing",
        CaseField.LastDecision => "last_decision",
        CaseField.OneHearing => "one_hearing",
        CaseField.AllHearings => "all_hearings",
        _ => field.ToString().ToLowerInvariant(),
    };

    /// <summary>v1.122: hazem.case_status_sessions.items_told («court,next_hearing»); unknown codes are dropped.</summary>
    public static IReadOnlyList<CaseField>? Parse(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ? null : [.. stored.Split(',').Select(From).OfType<CaseField>().Distinct()];

    public static string? Join(IReadOnlyList<CaseField>? items) => items is { Count: > 0 } ? string.Join(",", items.Select(Code)) : null;
}

/// <summary>
/// One sender's place in the case question (hazem.case_status_sessions). <see cref="Linked"/>: Watheq knows this sender (a username
/// sender's phone was matched once). <see cref="Cases"/>: kept while he picks one of 3 or more, and while they were just told (v1.122).
/// <see cref="ItemsTold"/> (v1.122): the items of his case told one by one since his case was told; one asked again goes the usual
/// way (the office), never the same answer twice.
/// </summary>
public sealed record CaseSession(string WaId, CaseStep Step, bool Linked, string? Token, DateTimeOffset? TokenUntil,
    IReadOnlyList<WatheqCase>? Cases, int Asked, DateTimeOffset UpdatedAt, IReadOnlyList<CaseField>? ItemsTold = null,
    string? HearingTold = null, CaseAsk? FirstAsk = null)
{
    public static CaseSession New(string waId, DateTimeOffset now) => new(waId, CaseStep.None, false, null, null, null, 0, now);
}

/// <summary>
/// v1.122 (the owner: «Yes, fix it» to his test, 2026-12-17: «قضيتي بتاعت يوم 16/11 حصل فيها ايه» asked for his digits, then
/// told the case in general): what he asked when the question for his digits began, answered once he is proved, if it can be.
/// </summary>
public sealed record CaseAsk(CaseField Field, string? Words, IReadOnlyList<HearingPick>? Picks);

public interface ICaseSessionStore
{
    Task<CaseSession?> LoadAsync(string waId, CancellationToken ct);

    Task SaveAsync(CaseSession session, CancellationToken ct);
}

/// <summary>One plain line for a decision of kind «أخرى», or why there is none.</summary>
public sealed record SimplifyOutcome(string? Line, string? Failure, AiUsage? Usage = null);

/// <summary>The AI's only part: a court decision's text (no number, no date: placeholders) in at most two plain lines.</summary>
public interface IDecisionSimplifier
{
    Task<SimplifyOutcome> SimplifyAsync(string maskedText, HazemSettings settings, CancellationToken ct);
}

/// <summary>The approved texts of the case question (drafts until the lawyer reviews them, DECISIONS v1.121).</summary>
public static class CaseTexts
{
    public const string AskLast4 = "case_status_ask_last4";
    public const string AskLast4Again = "case_status_ask_last4_again";
    public const string AskPhone = "case_status_ask_phone";
    public const string AskPhoneAgain = "case_status_ask_phone_again";
    public const string NoMatch = "case_status_no_match";
    public const string NoTries = "case_status_no_tries";
    public const string Locked = "case_status_locked";
    public const string Ambiguous = "case_status_ambiguous";
    public const string NoCases = "case_status_no_cases";
    public const string Which = "case_status_which";
    public const string ListButton = "case_status_list_button";
    public const string Reply = "case_status_reply";

    public const string Title = "case_status_title";
    public const string TitleNoCourt = "case_status_title_no_court";
    public const string FileTitle = "case_status_file_title";
    public const string FileTitleNoCourt = "case_status_file_title_no_court";
    public const string Session = "case_status_session";
    public const string Adjourned = "case_status_adjourned";
    public const string AdjournedNoTime = "case_status_adjourned_no_time";
    public const string Reserved = "case_status_reserved";
    public const string Expert = "case_status_expert";
    public const string Reopened = "case_status_reopened";
    public const string Transferred = "case_status_transferred";
    public const string Judgment = "case_status_judgment";
    public const string StruckOff = "case_status_struck_off";
    public const string Stayed = "case_status_stayed";
    public const string OtherFallback = "case_status_other_fallback";
    public const string Requirements = "case_status_requirements";
    public const string SuggestLawyer = "case_status_suggest_lawyer";
    public const string Awaiting = "case_status_awaiting";
    public const string NoSession = "case_status_no_session";
    public const string Next = "case_status_next";
    public const string NextNoTime = "case_status_next_no_time";

    /// <summary>Every one of them approved and active, or the case question does not run (never half an answer).</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        AskLast4, AskLast4Again, AskPhone, AskPhoneAgain, NoMatch, NoTries, Locked, Ambiguous, NoCases, Which, ListButton, Reply,
        Title, TitleNoCourt, FileTitle, FileTitleNoCourt, Session, Adjourned, AdjournedNoTime, Reserved, Expert, Reopened, Transferred,
        Judgment, StruckOff, Stayed, OtherFallback, Requirements, SuggestLawyer, Awaiting, NoSession, Next, NextNoTime,
    ];
}

/// <summary>What the client typed, read by code (never the AI: his national ID's digits never reach it).</summary>
public static partial class CaseInput
{
    /// <summary>His words as he typed them (not the redacted AI input: the phone number is the answer here).</summary>
    public static string Words(Turn turn) =>
        string.Join("\n", turn.Messages.Where(m => m.Interactive is null && m.Button is null)
            .Select(m => m.Text ?? (m.Transcript is { Status: Transcript.Done, Text: { } t } ? t : null))
            .Where(t => !string.IsNullOrWhiteSpace(t)));

    /// <summary>The runs of digits in his words, Arabic-Indic digits read as Latin ones («٢٣٧٥» → «2375»).</summary>
    public static IReadOnlyList<string> Runs(string words) =>
        [.. Digits().Matches(Latin(words)).Select(m => m.Value)];

    public static string Latin(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            sb.Append(c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c is >= '۰' and <= '۹' ? (char)('0' + (c - '۰')) : c);
        }

        return sb.ToString();
    }

    /// <summary>
    /// The last 4 digits of the national ID: the one run of 4, or the whole ID (14) whose last 4 are taken. Two runs that may be
    /// them («مواليد 1990 وآخره 2375»), or none: null, asked again and never guessed (a guess costs him one of Watheq's tries).
    /// </summary>
    public static string? Last4(IEnumerable<string> runs) =>
        runs.Where(MayBeId).ToList() is [var only] ? only[^4..] : null;

    /// <summary>A run that may be his national ID's digits: its last 4, or the whole ID (14).</summary>
    public static bool MayBeId(string run) => run.Length is 4 or 14;

    /// <summary>Letters beside the digits (any script): the bare answer is digits alone («أرقام من غير حروف»).</summary>
    public static bool HasLetters(string words) => words.Any(char.IsLetter);

    /// <summary>
    /// The case he typed at «تقصد أنهي قضية؟ … اكتب رقمها»: its place in the list («2»، «رقم 2»), else its own number («1520»،
    /// «1520 لسنة 2026»، «0003»): the one case whose case or file number has every number he wrote. 0: none, or more than one.
    /// </summary>
    public static int Picked(string words, IReadOnlyList<WatheqCase> cases)
    {
        var runs = Runs(words);
        if (runs is [var only] && only[0] != '0' && int.TryParse(only, out var place) && place >= 1 && place <= cases.Count)
        {
            return place;
        }

        if (runs.Count == 0)
        {
            return 0;
        }

        var fits = cases.Select((c, i) => (Numbers: Runs($"{c.CaseNumber} {c.FileNumber}"), Place: i + 1))
            .Where(c => runs.All(r => c.Numbers.Any(n => n.TrimStart('0') == r.TrimStart('0'))))
            .ToList();
        return fits is [var one] ? one.Place : 0;
    }

    /// <summary>An Egyptian mobile number as the office writes it («01xxxxxxxxx»), with or without +20 / 0020; null otherwise.</summary>
    public static string? Phone(string words) => At(words) is { } m ? "0" + m.Match.Groups[1].Value : null;

    /// <summary>The last 4 digits written beside the phone number (the phone's own digits never count).</summary>
    public static string? Last4Beside(string words, string phone)
    {
        if (At(words) is not { } m)
        {
            return null;
        }

        var rest = m.In.Remove(m.Match.Index, m.Match.Length).Insert(m.Match.Index, " ");
        return Last4(Digits().Matches(rest).Select(x => x.Value));
    }

    /// <summary>The mobile number as written; else with the spaces inside numbers taken out («010 0000 0000»).</summary>
    private static (Match Match, string In)? At(string words)
    {
        var latin = Latin(words);
        var m = Mobile().Match(latin);
        if (m.Success)
        {
            return (m, latin);
        }

        var joined = Spaced().Replace(latin, "");
        m = Mobile().Match(joined);
        return m.Success ? (m, joined) : null;
    }

    /// <summary>
    /// «أكلم المحامي», the words the case answers tell him to write: read by code as «أكلم حد من المكتب» (sv:human), so the office
    /// has him at once (B-12) whatever the AI would make of them. Only these words alone (quotes, «عايز» and punctuation aside).
    /// </summary>
    public static bool IsTalkToLawyer(Turn turn)
    {
        if (turn.Messages.Count == 0 || turn.Messages.Any(m => m.Type != MessageType.Text || m.Interactive is not null || m.Button is not null))
        {
            return false;
        }

        var said = NotLetters().Replace(Words(turn), " ").Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا');
        var words = said.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w is not ("عايز" or "عاوز" or "عايزه" or "عاوزه")).ToArray();
        return words is ["اكلم", "المحامي" or "المحامى"];
    }

    [GeneratedRegex(@"[^\p{L}]+")]
    private static partial Regex NotLetters();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    // digits written in groups («010 1234 5678», «010-1234-5678») are one number
    [GeneratedRegex(@"(?<=\d)[ \-.](?=\d)")]
    private static partial Regex Spaced();

    [GeneratedRegex(@"(?<!\d)(?:\+?20|0020|0)?(1[0125]\d{8})(?!\d)")]
    private static partial Regex Mobile();
}

/// <summary>
/// The «أخرى» decision for the AI: every number and date out ({رقم1}, {تاريخ1}…) before it goes, and put back after, only when the
/// line came back with exactly the placeholders sent, no digit of its own, and at most two lines. Otherwise null (the fallback text).
/// </summary>
public static partial class DecisionMask
{
    public const int MaxChars = 250;

    public static (string Masked, IReadOnlyDictionary<string, string> Values) Mask(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var (dates, numbers) = (0, 0);
        // one pass, dates first: a placeholder's own digit is never read as a number
        var masked = ValueRx().Replace(CaseInput.Latin(text), m =>
        {
            var key = m.Groups["date"].Success ? $"{{تاريخ{++dates}}}" : $"{{رقم{++numbers}}}";
            values[key] = m.Value;
            return key;
        });
        return (masked, values);
    }

    public static string? Restore(string? line, IReadOnlyDictionary<string, string> values)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        line = line.Trim();
        var found = PlaceholderRx().Matches(line).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var withoutSlots = PlaceholderRx().Replace(line, "");
        if (!found.SetEquals(values.Keys) || withoutSlots.Any(char.IsDigit) || withoutSlots.IndexOfAny(['{', '}', '[', ']']) >= 0
            || line.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length > 2 || line.Length > MaxChars)
        {
            return null;
        }

        return PlaceholderRx().Replace(line, m => values[m.Value]);
    }

    [GeneratedRegex(@"(?<date>\d{1,4}\s*[/\-.]\s*\d{1,2}\s*[/\-.]\s*\d{1,4})|(?<num>\d+(?:[.,٫]\d+)*)")]
    private static partial Regex ValueRx();

    [GeneratedRegex(@"\{(?:رقم|تاريخ)\d+\}")]
    private static partial Regex PlaceholderRx();
}

/// <summary>A case said in the approved texts, filled with Watheq's values (one block per case).</summary>
public static partial class CaseReply
{
    private static readonly string[] Days = ["الأحد", "الاتنين", "التلات", "الأربع", "الخميس", "الجمعة", "السبت"];

    /// <summary>«الخميس 10/1/2027»; null when Watheq's date cannot be read.</summary>
    public static string? Date(string? iso) =>
        DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? $"{Days[(int)d.DayOfWeek]} {d.Day}/{d.Month}/{d.Year}"
            : null;

    /// <summary>«9 الصبح»، «2:30 الضهر» from «HH:MM»; null otherwise.</summary>
    public static string? Time(string? hhmm) =>
        TimeOnly.TryParseExact(hhmm, ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? BookingWords.Clock(t.Hour * 60 + t.Minute)
            : null;

    /// <summary>A short name for a case in a list or a line: «قضية رقم 1520 لسنة 2026», else «ملف رقم WTQ-2026-0003».</summary>
    public static string Name(WatheqCase c) =>
        !string.IsNullOrWhiteSpace(c.CaseNumber) ? "قضية " + Clean(c.CaseNumber) : "ملف رقم " + Clean(c.FileNumber ?? "");

    /// <summary>A list row's title (≤ 24 letters, WhatsApp's limit).</summary>
    public static string Row(WatheqCase c)
    {
        var name = !string.IsNullOrWhiteSpace(c.CaseNumber) ? Clean(c.CaseNumber) : Clean(c.FileNumber ?? c.CaseId);
        return name.Length <= InteractivePayload.MaxRowTitle ? name : name[..InteractivePayload.MaxRowTitle];
    }

    /// <summary>A value of Watheq's never opens a slot of its own: brackets and braces become parentheses.</summary>
    public static string Clean(string value) =>
        value.Replace('[', '(').Replace(']', ')').Replace('{', '(').Replace('}', ')').Trim();

    /// <summary>
    /// v1.122: Watheq said something that answers <paramref name="field"/> for this case (else his question goes the usual way).
    /// </summary>
    public static bool Has(WatheqCase c, CaseField field) => field switch
    {
        CaseField.Court => !string.IsNullOrWhiteSpace(c.Court),
        CaseField.CaseNumber => !string.IsNullOrWhiteSpace(c.CaseNumber) || !string.IsNullOrWhiteSpace(c.FileNumber),
        CaseField.NextHearing => c.AwaitingDecision is { } a && Date(a.Date) is not null || Date(c.NextHearing?.Date) is not null,
        CaseField.Requirements => !string.IsNullOrWhiteSpace(c.NextHearing?.Requirements) && c.AwaitingDecision is null
                                  && c.LastHearing?.Decision != "reserved_for_judgment",
        CaseField.LastDecision => c.AwaitingDecision is null && Date(c.LastHearing?.Date) is not null,
        _ => false,
    };

    /// <summary>
    /// v1.122: only the lines of the case's block that answer <paramref name="field"/>, under its title (the court and the number
    /// are the title itself). The same approved texts as <see cref="Render(WatheqCase, IReadOnlyDictionary{string, ApprovedText}, string?)"/>.
    /// </summary>
    public static string Render(WatheqCase c, IReadOnlyDictionary<string, ApprovedText> texts, string? otherLine, CaseField field)
    {
        string? T(string key, params (string Slot, string? Value)[] fill) => Line(texts, key, fill);
        var next = c.NextHearing;
        var nextDate = Date(next?.Date);
        var nextTime = Time(next?.Time);
        var lines = new List<string?> { Title(c, texts) };
        switch (field)
        {
            case CaseField.NextHearing when c.AwaitingDecision is { } awaiting && Date(awaiting.Date) is { } awaited:
                lines.Add(T(CaseTexts.Awaiting, ("date", awaited)));
                break;
            case CaseField.NextHearing when nextDate is not null:
                lines.Add(nextTime is null ? T(CaseTexts.NextNoTime, ("date", nextDate)) : T(CaseTexts.Next, ("date", nextDate), ("time", nextTime)));
                break;
            case CaseField.Requirements:
                lines.Add(T(CaseTexts.Requirements, ("requirements", next?.Requirements)));
                break;
            case CaseField.LastDecision when c.LastHearing is { } last && Date(last.Date) is { } held:
                lines.Add(T(CaseTexts.Session, ("date", held)));
                lines.Add(Decision(last, nextDate, nextTime, otherLine, T) ?? T(CaseTexts.OtherFallback));
                if (last.Decision == "judgment") // its next step is the lawyer's, whoever won
                {
                    lines.Add(T(CaseTexts.SuggestLawyer));
                }

                break;
        }

        return string.Join("\n", lines.Where(l => !string.IsNullOrWhiteSpace(l)));
    }

    /// <summary>«قضية رقم 1520 لسنة 2026 – محكمة …» (or the file's number, with or without the court).</summary>
    internal static string? Title(WatheqCase c, IReadOnlyDictionary<string, ApprovedText> texts)
    {
        string? T(string key, params (string Slot, string? Value)[] fill) => Line(texts, key, fill);
        var court = string.IsNullOrWhiteSpace(c.Court) ? null : c.Court;
        return !string.IsNullOrWhiteSpace(c.CaseNumber)
            ? court is null ? T(CaseTexts.TitleNoCourt, ("case_number", c.CaseNumber)) : T(CaseTexts.Title, ("case_number", c.CaseNumber), ("court", court))
            : court is null ? T(CaseTexts.FileTitleNoCourt, ("file_number", c.FileNumber)) : T(CaseTexts.FileTitle, ("file_number", c.FileNumber), ("court", court));
    }

    internal static string? Line(IReadOnlyDictionary<string, ApprovedText> texts, string key, (string Slot, string? Value)[] fill)
    {
        if (fill.Any(f => string.IsNullOrWhiteSpace(f.Value)) || !texts.TryGetValue(key, out var t) || !t.Active)
        {
            return null;
        }

        return TextRenderer.Render(t, fill.ToDictionary(f => f.Slot, f => Clean(f.Value!), StringComparer.Ordinal)).Text;
    }

    /// <summary>
    /// «اكتب أكلم المحامي» after the decision: when Watheq asks for it, and after every judgment (v1.122: its next step is the
    /// lawyer's to tell, whoever won).
    /// </summary>
    public static bool Lawyer(LastHearing last) => last.SuggestLawyer || last.Decision == "judgment";

    /// <summary>The case's block; <paramref name="otherLine"/>: the AI's plain line for a decision «أخرى» (null: the fallback).</summary>
    public static string Render(WatheqCase c, IReadOnlyDictionary<string, ApprovedText> texts, string? otherLine)
    {
        var lines = new List<string?>();
        string? T(string key, params (string Slot, string? Value)[] fill) => Line(texts, key, fill);

        lines.Add(Title(c, texts));

        var next = c.NextHearing;
        var nextDate = Date(next?.Date);
        var nextTime = Time(next?.Time);
        if (c.AwaitingDecision is { } awaiting && Date(awaiting.Date) is { } awaited)
        {
            lines.Add(T(CaseTexts.Awaiting, ("date", awaited)));
        }
        else if (c.LastHearing is { } last && Date(last.Date) is { } held)
        {
            lines.Add(T(CaseTexts.Session, ("date", held)));
            var decided = Decision(last, nextDate, nextTime, otherLine, T) ?? T(CaseTexts.OtherFallback);
            lines.Add(decided);
            // v1.122 (the owner: «أ، اعملها»): after «أخرى» (the AI's line or its fallback), the next hearing from Watheq, unless
            // the line already says that day: he always learns it, and never twice.
            if (last.Decision == "other" && nextDate is not null && !SaysDay(decided, next!.Date))
            {
                lines.Add(nextTime is null ? T(CaseTexts.NextNoTime, ("date", nextDate)) : T(CaseTexts.Next, ("date", nextDate), ("time", nextTime)));
            }

            // v1.121 (Watheq, the owner: «اعمل الاتنين»): what is due at the next hearing, never on a reserved case: «والحكم هيصدر
            // يوم …» says it already, and its requirements («النطق بالحكم») are the court's, not the client's.
            if (!string.IsNullOrWhiteSpace(next?.Requirements) && last.Decision != "reserved_for_judgment")
            {
                lines.Add(T(CaseTexts.Requirements, ("requirements", next.Requirements)));
            }

            if (Lawyer(last))
            {
                lines.Add(T(CaseTexts.SuggestLawyer));
            }
        }
        else if (nextDate is not null)
        {
            lines.Add(nextTime is null ? T(CaseTexts.NextNoTime, ("date", nextDate)) : T(CaseTexts.Next, ("date", nextDate), ("time", nextTime)));
            if (!string.IsNullOrWhiteSpace(next?.Requirements))
            {
                lines.Add(T(CaseTexts.Requirements, ("requirements", next.Requirements)));
            }
        }
        else
        {
            lines.Add(T(CaseTexts.NoSession));
        }

        return string.Join("\n", lines.Where(l => !string.IsNullOrWhiteSpace(l)));
    }

    private static string? Decision(LastHearing last, string? nextDate, string? nextTime, string? otherLine,
        Func<string, (string, string?)[], string?> t) => last.Decision switch
    {
        "adjourned" when nextDate is not null && nextTime is not null => t(CaseTexts.Adjourned, [("next_date", nextDate), ("time", nextTime)]),
        "adjourned" when nextDate is not null => t(CaseTexts.AdjournedNoTime, [("next_date", nextDate)]),
        "reserved_for_judgment" when nextDate is not null => t(CaseTexts.Reserved, [("next_date", nextDate)]),
        "referred_to_expert" when nextDate is not null => t(CaseTexts.Expert, [("next_date", nextDate)]),
        "reopened_for_pleading" when nextDate is not null => t(CaseTexts.Reopened, [("next_date", nextDate)]),
        "transferred" => t(CaseTexts.Transferred, []),
        // v1.122 (the owner: «يقول نص الحكم عادي», «موافق»): what the office wrote for him follows «صدر الحكم»; empty (the lawyer
        // tells him first): «صدر الحكم» alone. Who won (judgment_outcome) never leaves Watheq.
        "judgment" => string.IsNullOrWhiteSpace(last.DecisionText)
            ? t(CaseTexts.Judgment, [])
            : t(CaseTexts.Judgment, []) + "\n" + Clean(last.DecisionText),
        "struck_off" => t(CaseTexts.StruckOff, []),
        "stayed" => t(CaseTexts.Stayed, []),
        "other" when otherLine is not null => otherLine,
        _ => null, // a decision whose next date is missing, or one Hazem does not know: the fallback
    };

    /// <summary>
    /// v1.122: the line names that day (Watheq's «yyyy-MM-dd»), written «20/1/2027», «2027-01-20», «20-1-27» or in Arabic digits.
    /// A date written in words («20 يناير») is not read: the next hearing is said again, never left out.
    /// </summary>
    public static bool SaysDay(string? line, string? iso)
    {
        if (string.IsNullOrWhiteSpace(line)
            || !DateOnly.TryParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return false;
        }

        foreach (Match m in DateRx().Matches(CaseInput.Latin(line)))
        {
            var (a, b, c) = (m.Groups[1].Value, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), m.Groups[3].Value);
            var (y, d) = a.Length == 4 ? (int.Parse(a, CultureInfo.InvariantCulture), int.Parse(c, CultureInfo.InvariantCulture))
                : (int.Parse(c, CultureInfo.InvariantCulture), int.Parse(a, CultureInfo.InvariantCulture));
            if (y < 100)
            {
                y += 2000;
            }

            if (y == day.Year && b == day.Month && d == day.Day)
            {
                return true;
            }
        }

        return false;
    }

    // the dates DecisionMask takes out ({تاريخN}), day first («20/1/2027») or year first («2027-01-20»)
    [GeneratedRegex(@"(?<!\d)(\d{4}|\d{1,2})\s*[/\-.]\s*(\d{1,2})\s*[/\-.]\s*(\d{4}|\d{1,2})(?!\d)")]
    private static partial Regex DateRx();
}

/// <summary>
/// DECISIONS v1.121 (B-04.1): the case question, from «قضيتي وصلت لإيه» (or «📁 أنا موكل حالي») to the answer. Runs only with
/// hazem.case_status on and every one of its texts approved (<see cref="On"/>); Watheq not answering → the B-04 way, the office.
/// </summary>
public sealed class CaseStatusDesk(IWatheqClient watheq, ICaseSessionStore sessions, IDecisionSimplifier? simplifier = null,
    ICaseWriter? writer = null)
{
    public const string SwitchKey = "hazem.case_status";
    public const string PickPrefix = "cs:";

    /// <summary>A question left unanswered this long is forgotten (his next words are a new message).</summary>
    public static readonly TimeSpan SessionLife = TimeSpan.FromMinutes(30);

    /// <summary>Wrong-shaped answers (no 4 digits) before the question is let go.</summary>
    public const int MaxAsks = 3;

    /// <summary>
    /// v1.122 (the owner, 2026-12-15: «Yes, testers only»): the senders the case question runs for with hazem.case_status off, to
    /// test it on the live server before it opens to every client. Comma-separated, as hazem.recipients: a number as WhatsApp
    /// sends it («2010…»), a BSUID, or «@username». Empty: nobody (as v1.121).
    /// </summary>
    public const string TestersKey = "hazem.case_status_testers";

    /// <summary>
    /// v1.122 (the owner: «يبقى في زرار وهو مفتوح… بيروح للاي اي، وهو مقفول يبقى احنا شغالين زي ما احنا شغالين دلوقتي»): on, each
    /// case of the full answer is written by the AI from its facts (<see cref="CaseFacts"/>, checked by the code; anything wrong:
    /// the approved texts); off (the default), exactly as before. An item asked alone is always its approved lines.
    /// </summary>
    public const string WriterKey = "hazem.case_status_writer";

    public static bool On(HazemSettings settings, IReadOnlyDictionary<string, ApprovedText> texts) =>
        settings.Flag(SwitchKey) && TextsOn(texts);

    /// <summary>
    /// v1.122: on for this sender: the switch on for everyone, or he is one of <see cref="TestersKey"/>. Every text approved
    /// either way: a text turned off in «النصوص» is off for the testers too (never half an answer).
    /// </summary>
    public static bool OnFor(HazemSettings settings, IReadOnlyDictionary<string, ApprovedText> texts, Turn turn) =>
        (settings.Flag(SwitchKey) || HazemResponder.IsListed(settings, TestersKey, turn)) && TextsOn(texts);

    private static bool TextsOn(IReadOnlyDictionary<string, ApprovedText> texts) =>
        CaseTexts.All.All(k => texts.TryGetValue(k, out var t) && t.Active);

    /// <summary>
    /// What to say. <see cref="Unavailable"/>: Watheq could not answer: the office has it as before (B-04). <see cref="ToOffice"/>:
    /// he proved who he is but picked no case after being asked again: the office has his message the same way (B-04).
    /// </summary>
    public sealed record Outcome(IReadOnlyList<ReplyStep> Steps, string Note, bool Unavailable = false, IReadOnlyList<AiUsage>? Usage = null,
        bool ToOffice = false);

    /// <summary>A sender whose WhatsApp hides his number (a BSUID such as «EG.xxxx»): his phone is asked the first time.</summary>
    public static bool HidesNumber(string waId) => !waId.All(char.IsAsciiDigit);

    /// <summary>
    /// His answer to the question waiting (the 4 digits, the phone, the case he picks). Null when nothing waits or his words are no
    /// answer to it (no digit, no number that may be the answer, another button, a picture or a file): the question is let go and
    /// the turn goes on as any other. A voice note is read by its transcript, by the same rules (never by the AI).
    /// </summary>
    public async Task<Outcome?> ContinueAsync(Turn turn, IReadOnlyDictionary<string, ApprovedText> texts, HazemSettings settings,
        DateTimeOffset now, CancellationToken ct)
    {
        var s = await sessions.LoadAsync(turn.WaId, ct);
        if (s is null || s.Step is CaseStep.None or CaseStep.Told)
        {
            return null;
        }

        if (now - s.UpdatedAt > SessionLife || turn.Messages.Any(m => m.IsMedia && m.Type != MessageType.Audio))
        {
            return await LetGoAsync(s, now, ct);
        }

        var pressed = turn.Messages.LastOrDefault(m => m.Interactive?.Id is not null)?.Interactive?.Id;
        var words = CaseInput.Words(turn);
        var runs = CaseInput.Runs(words);
        if (pressed is null && runs.Count == 0
            && turn.Messages.Any(m => m.Type == MessageType.Audio && m.Transcript is not { Status: Transcript.Done }))
        {
            return null; // a voice note not heard: its own reply, and the question still waits (his digits, typed next, stay with code)
        }

        if (pressed is not null && !(s.Step == CaseStep.PickCase && pressed.StartsWith(PickPrefix, StringComparison.Ordinal))
            || pressed is null && runs.Count == 0)
        {
            return await LetGoAsync(s, now, ct);
        }

        var letters = pressed is null && CaseInput.HasLetters(words);
        switch (s.Step)
        {
            case CaseStep.AskLast4:
                // only his digits answer, «أرقام من غير حروف» as the question says again: words beside a number that may be them
                // («عايز أدفع الـ 1500 الباقيين»، «اتفضل 2375») are asked again, never sent to Watheq (a try) or the AI; words with no
                // such number are another message
                if (letters && !runs.Any(CaseInput.MayBeId))
                {
                    return await LetGoAsync(s, now, ct);
                }

                if (letters || CaseInput.Last4(runs) is not { } last4)
                {
                    return await AgainAsync(s, CaseTexts.AskLast4Again, now, ct);
                }

                return await AnsweredAsync(s, await watheq.VerifyAsync(s.WaId, last4, null, ct), texts, settings, now, ct);

            case CaseStep.AskPhone:
                // his phone and his digits in one message (words allowed: a mobile number beside them says it is the answer)
                if (CaseInput.Phone(words) is not { } phone || CaseInput.Last4Beside(words, phone) is not { } four)
                {
                    if (letters && CaseInput.Phone(words) is null && !runs.Any(CaseInput.MayBeId))
                    {
                        return await LetGoAsync(s, now, ct);
                    }

                    return await AgainAsync(s, CaseTexts.AskPhoneAgain, now, ct);
                }

                return await AnsweredAsync(s, await watheq.VerifyAsync(s.WaId, four, phone, ct), texts, settings, now, ct);

            default: // PickCase: a row of the list, its place, or the case's own number
                var cases = s.Cases ?? [];
                var index = pressed is not null ? int.TryParse(pressed[PickPrefix.Length..], out var p) ? p : 0
                    : CaseInput.Picked(words, cases);
                if (index >= 1 && index <= cases.Count)
                {
                    await sessions.SaveAsync(s with { Step = CaseStep.Told, Cases = [cases[index - 1]], Asked = 0, UpdatedAt = now, ItemsTold = null, HearingTold = null, FirstAsk = null }, ct);
                    if (await FirstAskAsync(s, texts, settings, now, ct) is { } first)
                    {
                        return first;
                    }

                    return await TellAsync([cases[index - 1]], texts, settings, ct, "case picked");
                }

                if (letters)
                {
                    return await LetGoAsync(s, now, ct); // words naming none of his cases: another message
                }

                return await AgainAsync(s, CaseTexts.Which, now, ct, Pick(cases));
        }
    }

    /// <summary>The question waiting is forgotten: his message goes on as any other.</summary>
    private async Task<Outcome?> LetGoAsync(CaseSession s, DateTimeOffset now, CancellationToken ct)
    {
        await sessions.SaveAsync(s with { Step = CaseStep.None, Cases = null, Asked = 0, UpdatedAt = now, FirstAsk = null }, ct);
        return null;
    }

    /// <summary>
    /// v1.122: his cases were told him (or that he has none) less than <see cref="SessionLife"/> ago. His words about them now
    /// («ايه ده ازاي حصل كده»، a complaint) are another message, answered the usual way (B-04: the office), not his cases again.
    /// </summary>
    public async Task<bool> ToldLatelyAsync(string waId, DateTimeOffset now, CancellationToken ct) =>
        await sessions.LoadAsync(waId, ct) is { Step: CaseStep.Told } s && now - s.UpdatedAt < SessionLife;

    /// <summary>
    /// v1.122 (the owner: «قضيتي في محكمة ايه… الحاجات اللي ينفع تتقال له»): his cases were just told and he asks one item of them
    /// («الجلسة الجاية امتى»): only its lines, from the cases told (no call to Watheq, no new text). Null when his cases were not
    /// just told, or Watheq said nothing that answers it («مطلوب مني ايه» with nothing due): his question goes the usual way.
    /// v1.122 (Ahmed Amin's test, 2026-12-16: «المطلوب ده مطلوب مني انا اوفره ؟» got the requirements line twice): an item already
    /// told him on its own is never told again: asking it again means he needs a person (the office).
    /// </summary>
    public async Task<Outcome?> FieldAsync(string waId, CaseField field, IReadOnlyDictionary<string, ApprovedText> texts,
        HazemSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        if (await sessions.LoadAsync(waId, ct) is not { Step: CaseStep.Told, Cases: { Count: > 0 } told } s || now - s.UpdatedAt >= SessionLife
            || s.ItemsTold?.Contains(field) == true)
        {
            return null;
        }

        var answering = told.Where(c => CaseReply.Has(c, field)).ToList();
        if (answering.Count == 0)
        {
            return null;
        }

        await sessions.SaveAsync(s with { UpdatedAt = now, ItemsTold = [.. s.ItemsTold ?? [], field] }, ct);
        return await TellAsync(answering, texts, settings, ct, $"case status: {CaseFields.Code(field)} told", field);
    }

    /// <summary>
    /// v1.122 (the owner: «حصل ايه في جلسة 12/12؟», «اعمل الصح»): his cases just told, he names one hearing (<see
    /// cref="CaseField.OneHearing"/>) or asks for them all (<see cref="CaseField.AllHearings"/>). Null, so the office answers, when
    /// the texts are not approved, Watheq sent no hearings, the hearing he names is not one (or more than one) of them, or he
    /// asks again what he was just told.
    /// </summary>
    public async Task<Outcome?> HearingAsync(string waId, CaseField field, string? words, IReadOnlyList<HearingPick>? picks,
        IReadOnlyDictionary<string, ApprovedText> texts, DateTimeOffset now, CancellationToken ct)
    {
        if (!HearingTexts.On(texts) || !texts.ContainsKey(CaseTexts.Reply)
            || await sessions.LoadAsync(waId, ct) is not { Step: CaseStep.Told, Cases: { Count: > 0 } told } s || now - s.UpdatedAt >= SessionLife)
        {
            return null;
        }

        if (field == CaseField.AllHearings)
        {
            var blocks = told.Select(c => CaseHearings.RenderList(c, texts)).OfType<string>().ToList();
            if (blocks.Count == 0 || s.ItemsTold?.Contains(field) == true)
            {
                return null;
            }

            var end = told.Any(CaseHearings.HasJudgment) ? $"\n{texts[CaseTexts.SuggestLawyer].Text}" : "";
            await sessions.SaveAsync(s with { UpdatedAt = now, ItemsTold = [.. s.ItemsTold ?? [], field] }, ct);
            return new Outcome([new ReplyStep(CaseTexts.Reply, Fill: new Dictionary<string, string>
            {
                ["cases"] = string.Join("\n\n", blocks) + "\n" + texts[HearingTexts.ListFooter].Text + end,
            })], "case status: all hearings told");
        }

        var named = field == CaseField.OneHearing ? CaseHearings.FindAll(told, words, picks, s.HearingTold) : [];
        if (named.Count == 0 || named is [var again] && again.Hearing.Date == s.HearingTold)
        {
            return null;
        }

        string said;
        if (named is [var found])
        {
            // the last held hearing is the case's last decision: its own lines (with the next hearing), as when he asks for it alone
            said = found.IsLast && found.Case.AwaitingDecision is null && found.Case.LastHearing?.Date == found.Hearing.Date
                ? CaseReply.Render(found.Case, texts, null, CaseField.LastDecision)
                : CaseHearings.RenderOne(found, texts);
        }
        else
        {
            // v1.122 (the owner, 2026-12-17: «اول جلسه… بعدها اخر جلسه»): each hearing he names, up to ManyMax; more: «اكتب تاريخها»
            said = CaseHearings.RenderMany([.. named.Take(CaseHearings.ManyMax)], texts)
                   + (named.Count > CaseHearings.ManyMax ? "\n" + texts[HearingTexts.ListFooter].Text : "");
        }

        var toldNow = named.Take(CaseHearings.ManyMax).ToList();
        await sessions.SaveAsync(s with { UpdatedAt = now, HearingTold = toldNow[^1].Hearing.Date }, ct);
        return new Outcome([new ReplyStep(CaseTexts.Reply, Fill: new Dictionary<string, string> { ["cases"] = said })],
            toldNow.Count == 1 ? "case status: one hearing told" : $"case status: {toldNow.Count} hearings told");
    }

    /// <summary>«قضيتي وصلت لإيه» or «📁 أنا موكل حالي»: his cases at once while his last check holds (5 minutes), else the question.</summary>
    public async Task<Outcome> StartAsync(string waId, IReadOnlyDictionary<string, ApprovedText> texts, HazemSettings settings,
        DateTimeOffset now, CancellationToken ct, CaseAsk? ask = null)
    {
        var s = (await sessions.LoadAsync(waId, ct) ?? CaseSession.New(waId, now)) with { FirstAsk = ask };
        var answering = false; // Watheq just answered with Hazem's key (his token had run out)
        if (s.Token is { } token && s.TokenUntil > now.AddSeconds(10))
        {
            var answer = await watheq.CasesAsync(token, ct);
            if (answer is not WatheqAnswer.Expired)
            {
                return await AnsweredAsync(s, answer, texts, settings, now, ct);
            }

            answering = true;
        }

        // never ask him for his digits when Watheq cannot take them (not set, not answering, or not taking Hazem's key): B-04 at once
        if (!answering && !await watheq.ReadyAsync(ct))
        {
            return new Outcome([], "case status: watheq not ready, not asked", Unavailable: true);
        }

        var step = HidesNumber(waId) && !s.Linked ? CaseStep.AskPhone : CaseStep.AskLast4;
        await sessions.SaveAsync(s with { Step = step, Token = null, TokenUntil = null, Cases = null, Asked = 0, UpdatedAt = now }, ct);
        return new Outcome([new ReplyStep(step == CaseStep.AskPhone ? CaseTexts.AskPhone : CaseTexts.AskLast4)], $"case status: asked {step}");
    }

    private async Task<Outcome> AgainAsync(CaseSession s, string key, DateTimeOffset now, CancellationToken ct, ReplyStep? step = null)
    {
        if (s.Asked + 1 >= MaxAsks)
        {
            await sessions.SaveAsync(s with { Step = CaseStep.None, Cases = null, Asked = 0, UpdatedAt = now, FirstAsk = null }, ct);
            // proved and still no case picked: the office has his message (B-04), never «مقدرتش أتأكد من البيانات»
            return s.Step == CaseStep.PickCase
                ? new Outcome([], "case status: no case picked after asking again, the office has it", ToOffice: true)
                : new Outcome([new ReplyStep(CaseTexts.NoTries)], "case status: no answer after asking again");
        }

        await sessions.SaveAsync(s with { Asked = s.Asked + 1, UpdatedAt = now }, ct);
        return new Outcome([step ?? new ReplyStep(key)], $"case status: asked again ({s.Step})");
    }

    /// <summary>
    /// v1.122: his cases just saved as told, what he asked first (a hearing, an item: <see cref="CaseSession.FirstAsk"/>) is the
    /// answer, as if asked now. Null when he asked in general, or it cannot be answered (a hearing not found, nothing that
    /// answers the item): his cases are told in general, as before.
    /// </summary>
    private async Task<Outcome?> FirstAskAsync(CaseSession s, IReadOnlyDictionary<string, ApprovedText> texts, HazemSettings settings,
        DateTimeOffset now, CancellationToken ct)
    {
        if (s.FirstAsk is not { } ask)
        {
            return null;
        }

        var said = ask.Field is CaseField.OneHearing or CaseField.AllHearings
            ? await HearingAsync(s.WaId, ask.Field, ask.Words, ask.Picks, texts, now, ct)
            : await FieldAsync(s.WaId, ask.Field, texts, settings, now, ct);
        return said is null ? null : said with { Note = $"{said.Note} (asked first)" };
    }

    private async Task<Outcome> AnsweredAsync(CaseSession s, WatheqAnswer answer, IReadOnlyDictionary<string, ApprovedText> texts,
        HazemSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        var idle = s with { Step = CaseStep.None, Cases = null, Asked = 0, UpdatedAt = now, FirstAsk = null };
        switch (answer)
        {
            case WatheqAnswer.Cases found:
                var held = idle with
                {
                    Linked = true,
                    Token = found.Token ?? s.Token,
                    TokenUntil = found.Token is null ? s.TokenUntil : now.AddSeconds(Math.Max(0, found.ExpiresIn)),
                };
                if (found.List.Count == 0)
                {
                    await sessions.SaveAsync(held with { Step = CaseStep.Told, ItemsTold = null, HearingTold = null }, ct);
                    return new Outcome([new ReplyStep(CaseTexts.NoCases)], "case status: no cases");
                }

                if (found.List.Count >= 3)
                {
                    var shown = found.List.Take(InteractivePayload.MaxRows).ToList();
                    await sessions.SaveAsync(held with { Step = CaseStep.PickCase, Cases = shown, FirstAsk = s.FirstAsk }, ct);
                    return new Outcome([Pick(shown)], $"case status: {found.List.Count} cases, asked which");
                }

                await sessions.SaveAsync(held with { Step = CaseStep.Told, Cases = found.List, ItemsTold = null, HearingTold = null }, ct);
                if (await FirstAskAsync(s, texts, settings, now, ct) is { } first)
                {
                    return first;
                }

                return await TellAsync(found.List, texts, settings, ct, $"case status: {found.List.Count} case(s) told");

            case WatheqAnswer.NoMatch { AttemptsLeft: > 0 } wrong:
                await sessions.SaveAsync(s with { Asked = 0, UpdatedAt = now }, ct);
                return new Outcome([new ReplyStep(CaseTexts.NoMatch, Fill: new Dictionary<string, string> { ["left"] = Tries(wrong.AttemptsLeft) })],
                    "case status: no match");

            case WatheqAnswer.NoMatch:
                await sessions.SaveAsync(idle, ct);
                return new Outcome([new ReplyStep(CaseTexts.NoTries)], "case status: no match, no tries left");

            case WatheqAnswer.Locked locked:
                await sessions.SaveAsync(idle, ct);
                return new Outcome([new ReplyStep(CaseTexts.Locked, Fill: new Dictionary<string, string>
                {
                    ["minutes"] = Math.Max(1, locked.RetryAfterMinutes).ToString(CultureInfo.InvariantCulture),
                })], "case status: locked");

            case WatheqAnswer.Ambiguous:
                await sessions.SaveAsync(idle, ct);
                return new Outcome([new ReplyStep(CaseTexts.Ambiguous)], "case status: ambiguous");

            case WatheqAnswer.Expired:
                var step = HidesNumber(s.WaId) && !s.Linked ? CaseStep.AskPhone : CaseStep.AskLast4;
                await sessions.SaveAsync(idle with { Step = step, Token = null, TokenUntil = null }, ct);
                return new Outcome([new ReplyStep(step == CaseStep.AskPhone ? CaseTexts.AskPhone : CaseTexts.AskLast4)], "case status: expired, asked again");

            default:
                await sessions.SaveAsync(idle, ct);
                return new Outcome([], $"case status: watheq unavailable ({(answer as WatheqAnswer.Unavailable)?.Reason})", Unavailable: true);
        }
    }

    /// <summary>One or two cases, one message: each block from the approved texts (the «أخرى» line from the AI, held by code).</summary>
    private async Task<Outcome> TellAsync(IReadOnlyList<WatheqCase> cases, IReadOnlyDictionary<string, ApprovedText> texts,
        HazemSettings settings, CancellationToken ct, string note, CaseField? only = null)
    {
        var usage = new List<AiUsage>();
        var blocks = new List<string>();
        foreach (var c in cases)
        {
            // v1.122: the writer's switch on: the case in the AI's words, checked; anything wrong: the approved texts below
            if (only is null && writer is not null && settings.Flag(WriterKey) && CaseFacts.Build(c) is { } facts)
            {
                var wrote = await writer.WriteAsync(facts.Text, settings, ct);
                if (wrote.Usage is { } wu)
                {
                    usage.Add(wu);
                }

                if (CaseFacts.Restore(wrote.Text, facts) is { } written)
                {
                    // «لو حابب تعرف الخطوة الجاية… اكتب أكلم المحامي»: the office's own line, never the AI's
                    var lawyer = c.LastHearing is { } lh && CaseReply.Lawyer(lh) && texts.TryGetValue(CaseTexts.SuggestLawyer, out var sl) && sl.Active
                        ? "\n" + sl.Text : "";
                    blocks.Add(written + lawyer);
                    note += "; written";
                    continue;
                }

                note += $"; writer fallback ({wrote.Failure ?? "guard"})";
            }

            string? other = null;
            if (c.LastHearing is { Decision: "other", DecisionText: { Length: > 0 } said } && simplifier is not null && c.AwaitingDecision is null
                && only is null or CaseField.LastDecision)
            {
                var (masked, values) = DecisionMask.Mask(said);
                var simplified = await simplifier.SimplifyAsync(masked, settings, ct);
                if (simplified.Usage is { } u)
                {
                    usage.Add(u);
                }

                other = DecisionMask.Restore(simplified.Line, values);
                note += other is null ? $"; other decision: fallback ({simplified.Failure ?? "guard"})" : "; other decision: simplified";
            }

            blocks.Add(only is { } field ? CaseReply.Render(c, texts, other, field) : CaseReply.Render(c, texts, other));
        }

        return new Outcome([new ReplyStep(CaseTexts.Reply, Fill: new Dictionary<string, string> { ["cases"] = string.Join("\n\n", blocks) })],
            note, Usage: usage);
    }

    private static ReplyStep Pick(IReadOnlyList<WatheqCase> cases) =>
        new(CaseTexts.Which,
            Fill: new Dictionary<string, string>
            {
                ["cases"] = string.Join("\n", cases.Select((c, i) => $"{i + 1}. {CaseReply.Name(c)}")),
            },
            Choices: new ReplyChoices(InteractivePayload.List,
                [.. cases.Select((c, i) => new ReplyChoice(PickPrefix + (i + 1).ToString(CultureInfo.InvariantCulture), Title: CaseReply.Row(c)))],
                CaseTexts.ListButton));

    /// <summary>«محاولة واحدة»، «محاولتين»، «3 محاولات».</summary>
    public static string Tries(int left) => left switch
    {
        1 => "محاولة واحدة",
        2 => "محاولتين",
        _ => $"{left} محاولات",
    };
}
