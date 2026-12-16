using System.Text;
using System.Text.RegularExpressions;
using Office.Application.Costs;
using Office.Application.Responders;

namespace Office.Application.CaseStatus;

/// <summary>What the AI wrote for one case, or why nothing (a failure: the approved texts go, as before).</summary>
public sealed record CaseWriteOutcome(string? Text, string? Failure, AiUsage? Usage = null);

/// <summary>
/// v1.122 (the owner: «نص القرار يروح للاي اي ويعمل بقى الاي اي رساله كويسه… بزرار»): one case's message in the AI's words, from
/// its facts with every value out (<see cref="CaseFacts"/>). Never throws.
/// </summary>
public interface ICaseWriter
{
    Task<CaseWriteOutcome> WriteAsync(string facts, HazemSettings settings, CancellationToken ct);
}

/// <summary>
/// v1.122: a case's facts for the AI with every value out: the case's name, the court, the dates, the time and every number or date
/// in the decision's text and the requirements become placeholders ({القضية}، {الجاية}، {رقم1}…). The AI writes with them; the code
/// takes its message only when it uses every placeholder, no other one, and no digit of its own, then puts the values back. So no
/// date, number, case or court reaches the client unless Watheq said it.
/// </summary>
public static partial class CaseFacts
{
    public const int MaxChars = 500;
    public const int MaxLines = 8;

    public sealed record Facts(string Text, IReadOnlyDictionary<string, string> Values);

    // the decision's kind in plain words, for the AI only (the decision's text says the rest). A judgment only with the text the
    // office wrote for him (v1.122, the owner: «يقول نص الحكم عادي»): without it, «صدر الحكم» in the approved texts, the lawyer
    // telling him first; who won (judgment_outcome) never leaves Watheq.
    private static string? Kind(string? decision) => decision switch
    {
        "adjourned" => "تأجيل",
        "reserved_for_judgment" => "حجز القضية للحكم",
        "referred_to_expert" => "إحالة القضية لخبير",
        "reopened_for_pleading" => "إعادة القضية للمرافعة",
        "transferred" => "إحالة القضية لمحكمة تانية",
        "struck_off" => "شطب القضية",
        "stayed" => "وقف القضية",
        "judgment" => "صدور حكم (نص القرار بيقول الحكم)",
        "other" => "قرار تاني (نص القرار بيقوله)",
        _ => null,
    };

    private const string Split = "\n§\n";

    /// <summary>
    /// The facts, or null when the AI has nothing to write: no hearing held with its date, or its decision not recorded yet
    /// (the approved texts say these).
    /// </summary>
    public static Facts? Build(WatheqCase c)
    {
        if (c.AwaitingDecision is not null || c.LastHearing is not { } last || CaseReply.Date(last.Date) is not { } held
            || Kind(last.Decision) is not { } kind || (last.Decision == "judgment" && string.IsNullOrWhiteSpace(last.DecisionText)))
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["{القضية}"] = CaseReply.Clean(CaseReply.Name(c)) };
        var facts = new StringBuilder();
        facts.Append("القضية: {القضية}\n");
        if (!string.IsNullOrWhiteSpace(c.Court))
        {
            values["{المحكمة}"] = CaseReply.Clean(c.Court);
            facts.Append("المحكمة: {المحكمة}\n");
        }

        values["{الجلسة}"] = held; // «الخميس 10/12/2026»: the AI writes «يوم» before it
        facts.Append("آخر جلسة: {الجلسة}\n");
        facts.Append("نوع القرار: ").Append(kind).Append('\n');

        // the decision's text and the requirements masked together: one numbering, no placeholder twice
        var said = string.IsNullOrWhiteSpace(last.DecisionText) ? null : CaseReply.Clean(last.DecisionText);
        var due = string.IsNullOrWhiteSpace(c.NextHearing?.Requirements) || last.Decision == "reserved_for_judgment"
            ? null : CaseReply.Clean(c.NextHearing!.Requirements!);
        var (masked, inText) = DecisionMask.Mask((said ?? "") + Split + (due ?? ""));
        foreach (var (k, v) in inText)
        {
            values[k] = v;
        }

        var parts = masked.Split(Split);
        if (said is not null)
        {
            facts.Append("نص القرار: ").Append(parts[0].Trim()).Append('\n');
        }

        if (CaseReply.Date(c.NextHearing?.Date) is { } next)
        {
            values["{الجاية}"] = next;
            facts.Append("الجلسة الجاية: {الجاية}\n");
            if (CaseReply.Time(c.NextHearing!.Time) is { } time)
            {
                values["{الساعة}"] = time; // «9 الصبح»
                facts.Append("ساعة الجلسة الجاية: {الساعة}\n");
            }
        }

        if (due is not null && parts.Length > 1)
        {
            facts.Append("المطلوب منه للجلسة الجاية: ").Append(parts[1].Trim()).Append('\n');
        }

        return new Facts(facts.ToString().TrimEnd(), values);
    }

    /// <summary>The AI's message with the values back, or null when it breaks a rule (the approved texts go instead).</summary>
    public static string? Restore(string? message, Facts facts)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        message = message.Trim();
        var found = SlotRx().Matches(message).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var rest = SlotRx().Replace(message, "");
        if (!found.SetEquals(facts.Values.Keys) || rest.Any(char.IsDigit) || rest.IndexOfAny(['{', '}', '[', ']']) >= 0
            || rest.Contains("http", StringComparison.OrdinalIgnoreCase)
            || message.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length > MaxLines || message.Length > MaxChars)
        {
            return null;
        }

        return SlotRx().Replace(message, m => facts.Values[m.Value]);
    }

    [GeneratedRegex(@"\{[^{}\s]{1,12}\}")]
    private static partial Regex SlotRx();
}
