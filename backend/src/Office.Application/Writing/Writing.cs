using System.Text;
using System.Text.RegularExpressions;
using Office.Application.Responders;
using Office.Application.Texts;
using Office.Application.Turns;
using Office.Application.Understanding;

namespace Office.Application.Writing;

// v1.41 (TASK 17): Hazem talks like a person. The code decides what is said (the approved text, already filled with the
// facts: the day, the time, his name as he typed it); a second AI call, «the writer», says it in its own words while it
// sees the conversation; the code checks every sentence before it goes, and anything doubtful sends the approved text.
// Only the everyday replies (Conversational.Purposes): never where to pay, a confirmation, a price list, a legal refusal,
// the Urfi questions or a template.

/// <summary>One line of the conversation, as the writer sees it (masked as for the classifier, T-09: text only).</summary>
public sealed record ChatLine(bool FromClient, string Text);

/// <summary>
/// What the writer is asked: the reply's purpose, the approved text it replaces (its facts are the only facts it may use),
/// how to call the client (« يا أستاذ محمد» or nothing), and the conversation, his message of this turn last.
/// </summary>
public sealed record WriteRequest(string Purpose, string Approved, string Call, IReadOnlyList<ChatLine> History)
{
    /// <summary>v1.45 (TASK 18): «حقايق المكتب», filled; the writer answers his question from them, and the guard allows their facts.</summary>
    public string Facts { get; init; } = "";

    /// <summary>v1.45: «woman», «man» or «unknown», for the verb forms («تحبي» / «تحب»).</summary>
    public string Client { get; init; } = ClientGender.Unknown;

    /// <summary>v1.45: the approved messages sent just before this one in the same turn (the price, the address): never repeated.</summary>
    public string Before { get; init; } = "";

    /// <summary>
    /// v1.112 (Ahmed Amin's chat, 2026-11-14 10:24: the written reply said his words stay private, and the approved privacy text
    /// right after it said it again): the approved messages sent right after this one in the same turn, never said in it.
    /// </summary>
    public string After { get; init; } = "";

    /// <summary>v1.56: the writer's refused reply and why (ReplyRetry), when this is its second try; null on the first.</summary>
    public string? Feedback { get; init; }
}

/// <summary>
/// v1.45 (TASK 18 §3.4): who the writer talks to, for the verb forms. The gender of the name he typed, and his own words when
/// they say otherwise: a woman writes «عايزه»، «محتاجه»، «جوزي».
/// </summary>
public static class ClientGender
{
    public const string Woman = "woman";
    public const string Man = "man";
    public const string Unknown = "unknown";

    private static readonly string[] WomanWords =
        ["عايزه", "عاوزه", "محتاجه", "خايفه", "مش عارفه", "جوزي", "طليقي", "انا ست", "أنا ست", "انا حامل", "أنا حامل", "متجوزة", "مطلقة"];

    /// <summary>
    /// v1.45: the approved texts' words to a man, and the same words to a woman. Only verbs and adjectives that speak to him;
    /// never a number, a name, an amount or a payment detail (the text stays the approved one otherwise).
    /// </summary>
    private static readonly (string Man, string Woman)[] ToWoman =
    [
        ("حوّلت", "حوّلتي"), ("حوّل", "حوّلي"), ("حول", "حولي"), ("ابعت", "ابعتي"), ("اختار", "اختاري"), ("اكتب", "اكتبي"),
        ("تحب", "تحبي"), ("حابب", "حابة"), ("عايز", "عايزة"), ("محتاج", "محتاجة"), ("دوس", "دوسي"), ("اضغط", "اضغطي"),
        ("قولّي", "قوليلي"), ("تقدر", "تقدري"), ("هتدفع", "هتدفعي"),
    ];

    /// <summary>The text with its words to him said to her (a whole word only: «تحب» never inside «تحبي»).</summary>
    public static string Feminine(string text)
    {
        foreach (var (man, woman) in ToWoman)
        {
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{Mn}}]){Regex.Escape(man)}(?![\p{{L}}\p{{Mn}}])", woman);
        }

        return text;
    }

    public static string Of(string? nameGender, IEnumerable<ChatLine> lines)
    {
        var words = string.Join(" ", lines.Where(l => l.FromClient).Select(l => l.Text));
        if (WomanWords.Any(w => words.Contains(w, StringComparison.Ordinal)))
        {
            return Woman;
        }

        return nameGender switch
        {
            "female" => Woman,
            "male" => Man,
            _ => Unknown,
        };
    }
}

/// <summary>One call to the writer: the sentence, or why there is none, and what it cost.</summary>
public sealed record WriterOutcome(
    string? Reply,
    string? FailureReason,
    string Model,
    string PromptVersion,
    int LatencyMs,
    int? InputTokens = null,
    int? OutputTokens = null)
{
    /// <summary>v1.48: the writer answered his question from «حقايق المكتب» (it says so in its output).</summary>
    public bool FromFacts { get; init; }

    /// <summary>v1.58: what the call used, split for its price (null: the provider told nothing).</summary>
    public Office.Application.Costs.TokenUsage? Tokens { get; init; }

    public const string NoKey = "no_key";
    public const string Timeout = "timeout";
    public const string Error = "error";
    public const string InvalidOutput = "invalid_output";
}

public interface IReplyWriter
{
    /// <summary>Never throws for an AI failure: the outcome says why.</summary>
    Task<WriterOutcome> WriteAsync(WriteRequest request, HazemSettings settings, CancellationToken ct);
}

/// <summary>The client's recent turns and Hazem's answers (hazem.turns), oldest first.</summary>
public interface IConversationHistory
{
    Task<IReadOnlyList<ChatLine>> RecentAsync(string waId, int turns, CancellationToken ct);
}

/// <summary>
/// What became of one written reply, kept in hazem.generated_replies: the text sent (null when the approved text went),
/// and <see cref="Guard"/> «passed» or why it was not used (a check of <see cref="ReplyGuard"/>, or the writer's failure).
/// </summary>
public sealed record WrittenReply(string IdempotencyKey, string Purpose, string? Text, string Guard, string Model, string PromptVersion,
    int LatencyMs, int? InputTokens, int? OutputTokens)
{
    /// <summary>v1.48: the sentence that went answered his question from the office facts (no task for the office then).</summary>
    public bool FromFacts { get; init; }

    /// <summary>
    /// v1.99 (Ahmed Amin's chat: an answer refused twice left nothing to see why): what the writer wrote and was refused, the
    /// first try and its retry, each with the check that refused it. Kept with the reply, never sent.
    /// </summary>
    public IReadOnlyList<RefusedDraft> Refused { get; init; } = [];

    public const string Passed = "passed";
}

/// <summary>v1.99: one written reply that did not go, and why (the guard's or the reviewer's reason).</summary>
public sealed record RefusedDraft(string Problem, string Text);

/// <summary>
/// v1.41 (§5): the code's check of a written sentence. Null when it may go; else why not. The facts are the approved text's:
/// a number, an amount or a legal word the approved text does not have never goes out in the writer's words.
/// </summary>
public static partial class ReplyGuard
{
    public const int MaxChars = 300;

    /// <summary>Words of the law: the writer never explains it (Hazem never answers a legal question).</summary>
    private static readonly string[] LegalWords =
    [
        "مادة", "المادة", "قانون رقم", "القانون رقم", "لسنة", "حبس", "الحبس", "عقوبة", "العقوبة", "غرامة", "سجن", "جنحة", "جناية",
        "حكم", "الحكم", "المحكمة هت", "حقك القانوني", "حقوقك القانونية", "من حقك", "يحق لك", "ترفع قضية", "ترفع دعوى", "النيابة",
        "استئناف", "نقض", "طعن", "حقك", "حقوقك", // v1.45: «مستحقاتك حقك» is an opinion on his rights
    ];

    /// <summary>Promises and certainty the office never gives.</summary>
    private static readonly string[] Promises =
    [
        "مضمون", "ضمان", "أكيد هتكسب", "اكيد هتكسب", "هتكسب", "هنكسب", "100%", "١٠٠٪", "خلال ساعة", "خلال ساعه", "حالًا", "حالا",
        // v1.48: telling the office is the code's act, never a promise of the writer's («هوصّله للمكتب» with no task behind it)
        "هوصّله", "هوصله", "هبلّغ", "هبلغ", "هيردوا", "هيرد عليك", "هيرد على حضرتك",
        "فورًا", "فورا", "دلوقتي حالا", "مجانًا", "مجانا", "ببلاش", "خصم", "عرض خاص", "بالظبط", "بالضبط",
    ];

    private static readonly string[] Money = ["جنيه", "جنية", "ج.م", "دولار", "ريال", "فلوس", "تحويل", "انستا", "InstaPay", "محفظة", "كاش",
        "حوّل", "حول ", "حولي", "ادفع", "إدفع", "تدفع", "هتدفع"]; // v1.45: the verbs of paying too

    public static string? Problem(string? reply, WriteRequest request, string? previous)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return "empty";
        }

        var text = reply.Trim();
        // v1.49: a long approved text (the offer with the urgent line) leaves room for the answer to his question
        if (text.Length > Math.Max(MaxChars, request.Approved.Length + 120))
        {
            return "too_long";
        }

        if (Link().IsMatch(text))
        {
            return "link";
        }

        var letters = text.Count(char.IsLetter);
        if (letters == 0 || text.Count(c => c is >= '؀' and <= 'ۿ') * 2 < letters)
        {
            return "not_arabic";
        }

        // Every number in the sentence is one of the approved text's or the office facts' (Arabic-Indic digits read as digits).
        var given = request.Approved + "\n" + request.Facts;
        var allowed = Numbers(given).ToHashSet(StringComparer.Ordinal);
        if (Numbers(text).Any(n => !allowed.Contains(n)))
        {
            return "number_not_given";
        }

        string? Word(string[] words) => words.FirstOrDefault(w =>
            text.Contains(w, StringComparison.OrdinalIgnoreCase) && !given.Contains(w, StringComparison.OrdinalIgnoreCase));
        if (Word(LegalWords) is not null)
        {
            return "legal_word";
        }

        if (Word(Promises) is not null)
        {
            return "promise";
        }

        if (Word(Money) is not null)
        {
            return "money";
        }

        // v1.45: Hazem speaks of himself as a man (the writer once wrote «فاهمة» to a woman)
        if (text.Contains("فاهمة", StringComparison.Ordinal))
        {
            return "self_feminine";
        }

        // v1.45: a word the writer misspelt at its end («إيهؤ»), or «حضرتي» for «حضرتك»
        if (Typo().IsMatch(text) || text.Contains("حضرتي", StringComparison.Ordinal))
        {
            return "typo";
        }

        // v1.45: what the office sent just before it in the same turn (a price, the address, the legal refusal) is never said
        // again, and never pointed to («اتقال فوق»): four words in a row from it, or a pointer, send the approved text instead.
        if (request.Before.Length > 0 && (Pointer().IsMatch(text) || SharesFourWords(text, request.Before)))
        {
            return "repeats_before";
        }

        // v1.112: what goes right after it in the same turn is never said in it: four words in a row from it, or its privacy line
        if (request.After.Length > 0 && (SharesFourWords(text, request.After) || SpeaksOfPrivacy(text) && SpeaksOfPrivacy(request.After)))
        {
            return "repeats_after";
        }

        if (previous is not null && Normal(previous) == Normal(text))
        {
            return "same_as_previous";
        }

        return null;
    }

    /// <summary>The digit runs of a text, Arabic-Indic and Persian digits read as ASCII.</summary>
    public static IEnumerable<string> Numbers(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            sb.Append(c switch
            {
                >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
                _ => c,
            });
        }

        // v1.45: «1,000» and «1000» are one number (the thousands' comma, Arabic «٬» too, between digits)
        return Digits().Matches(Thousands().Replace(sb.ToString(), "")).Select(m => m.Value);
    }

    [GeneratedRegex(@"(?<=[0-9])[,٬](?=[0-9]{3})")]
    private static partial Regex Thousands();

    private static string Normal(string s) => Space().Replace(s, " ").Trim();

    /// <summary>v1.111: the reply holds the whole of the message before it (a word or two put in front of the same text).</summary>
    public static bool HoldsWhole(string reply, string previous) =>
        Normal(previous) is { Length: > 0 } before && Normal(reply).Contains(before, StringComparison.Ordinal);

    /// <summary>v1.79: the words say something is or will be registered or booked («سجلت»، «هسجلها»، «أسجلك»، «حجزتلك»، «اتحجز»).</summary>
    public static bool SaysBooked(string text) => Booked().IsMatch((text ?? "").Replace("ّ", "", StringComparison.Ordinal));

    [GeneratedRegex(@"سجل|حجزت|هحجز|حنحجز|هنحجز|[أا]حجزل|اتحجز|نحجزل")]
    private static partial Regex Booked();

    /// <summary>v1.70: the words say something stays secret or private («سري», «سرية», «أسرار», «خصوصية») — never «سريع».</summary>
    public static bool SpeaksOfPrivacy(string text) => Privacy().IsMatch(text ?? "");

    /// <summary>
    /// v1.70: he fears or asks whether anyone will know («حد هيعرف؟», «خايف مراتي تعرف»), the other way to speak of privacy.
    /// Read wide on purpose: it only lets a privacy sentence through, it never adds one.
    /// </summary>
    public static bool AsksWhoKnows(string text) => WhoKnows().IsMatch(text ?? "");

    [GeneratedRegex(@"(?<!\p{L})(?:[بو]?(?:ال)?سر(?:ي|ية|يه|ّي|ّية|ّيه)?|(?:ال)?[أا]سرار(?:ه|ها|هم|ك|ي)?|(?:ال)?خصوصي(?:ة|ه)?)(?!\p{L})")]
    private static partial Regex Privacy();

    [GeneratedRegex(@"خايف|قلقان|فضيح|(?<!\p{L})م?حدش?(?!\p{L})|(?<!\p{L})[هح]?[يت]عرف(?:وا|و)?(?!\p{L})")]
    private static partial Regex WhoKnows();

    internal static bool SharesFourWords(string text, string before)
    {
        static string[] Words(string s) => Regex.Split(s, @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToArray();
        var b = Words(before);
        var said = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 4 <= b.Length; i++)
        {
            said.Add(string.Join(' ', b, i, 4));
        }

        var t = Words(text);
        for (var i = 0; i + 4 <= t.Length; i++)
        {
            if (said.Contains(string.Join(' ', t, i, 4)))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"\p{L}ؤ(?=$|[\s؟?.!،,])")]
    private static partial Regex Typo();

    [GeneratedRegex(@"فوق|اتقال|اتبعتلك|زي ما قلت|زي ما قولت|زي ما ذكرت")]
    private static partial Regex Pointer();

    [GeneratedRegex(@"[0-9]+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"https?://|www\.|@|\.com\b", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}

/// <summary>
/// v1.41 (TASK 17): which approved texts the writer may say in its own words, and what each one is for (told to the writer).
/// Everything else (where to pay, confirmations, the services list, prices, the legal refusal, the Urfi questions, the name
/// and number questions, the abuse warning, the rating, templates) always goes as approved.
/// </summary>
public static class Conversational
{
    /// <summary>hazem.settings: the written replies on (true) or off (anything else: exactly the approved texts).</summary>
    public const string SwitchKey = "hazem.conversational";

    /// <summary>hazem.settings: the writer's model (empty: the classifier's model).</summary>
    public const string ModelKey = "ai.writer_model";

    /// <summary>The client's recent turns the writer sees.</summary>
    public const int HistoryTurns = 10;

    public static IReadOnlyDictionary<string, string> Purposes { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [TextKeys.Greeting] = "answer his greeting and ask how you can help",
        [TextKeys.Greeting2] = "answer his greeting and ask how you can help",
        [TextKeys.Greeting3] = "answer his greeting and ask how you can help",
        [TextKeys.Welcome] = "introduce yourself as Hazem from the office (v1.93: never say you are a digital assistant or an assistant unless he asks who or what you are, and never claim to be a person) and ask whether he wants to see the office's services or tell his matter (the buttons follow your sentence; v1.116: a third for a current client may be there too). v1.115: if his message already tells something about his matter or carries a paper's words (a report, a contract, a court paper), first say in a few words that you got it, naming it only as he named it and never what it means",
        [TextKeys.AskNeed] = "say that you got what he sent or told, naming it in a few words only as he named it (the report, the papers, what happened) and never what it means legally or medically, then ask what he needs the office to help him with about it (two buttons follow your sentence: the office's services, someone from the office)",
        [TextKeys.WelcomeChoose] = "ask whether he wants to see the office's services or tell his matter (the buttons follow your sentence; v1.116: a third for a current client may be there too)",
        [TextKeys.WelcomeBack] = "welcome him back by the first name given",
        [TextKeys.SituationUrgent] = "remind him he has a paid urgent consultation and when the lawyer will call",
        [TextKeys.SituationHeld] = "remind him which appointment is held for him and until when, waiting only for the transfer's photo",
        [TextKeys.SituationConfirmed] = "remind him his appointment is confirmed, its day and time",
        [TextKeys.SituationReview] = "remind him his appointment is held for him, its day and time; the office is reviewing his transfer and will send him the confirmation (never say it is confirmed)",
        [TextKeys.SituationAskTopic] = "invite him, if he likes, to write his matter briefly here so it reaches the lawyer before the appointment",
        // v1.99: what he asked about the appointment that passed, from the text (its service, day and time); the text goes when refused
        [TextKeys.SituationPast] = "answer what he asked about his appointment that passed, from the text (its service, its day and time, and that it passed); never say it is coming, confirmed or booked, nor that he came or that anything was done in it",
        [TextKeys.SituationOrder] = "tell him where his service request stands; he may ask about it here",
        [TextKeys.SituationTopic] = "tell him his matter arrived and the lawyer will see it",
        // v1.62 (the owner: «الرد كدا غلط والعميل مش هيفهم حاجه»): when he told the office something («مش هبعت المستندات دلوقتي»),
        // the reply says in a few words what he said, so he knows it was understood; never a promise
        [TextKeys.TopicReceived] = "tell him his message arrived and the office will see it; if he told something (for example that he will bring the documents on the day), say it back in a few words so he knows it was understood; never promise anything",
        [TextKeys.TopicReceived2] = "tell him his message arrived and the office will see it; if he told something, say it back in a few words so he knows it was understood; never promise anything",
        [TextKeys.TopicReceived3] = "tell him his message arrived and the office will see it; if he told something, say it back in a few words so he knows it was understood; never promise anything",
        // v1.46: «انا تعبان» gets a word of comfort before the question, never a cold «not clear»
        // v1.55: the comfort never promises («محدش هيعرف»، «مش هيحصل»): the only thing it may say is that what he tells the office
        // stays private with the office (the reviewer refused a comfort reply that promised nobody would know)
        [TextKeys.ServicesTell] = "ask him to tell his matter briefly (a short word of comfort first ONLY when his own words say he is tired, upset or in trouble — never assumed from a button or a kind word (v1.97): «فاهم إن الموضوع مقلقك» and that what he tells the office stays private with the office; NEVER say or hint that nobody will know, that it will not happen, or that all will be fine)",
        [TextKeys.Unclear] = "say kindly you did not understand and ask what he needs (a short word of comfort first when he sounds tired or upset; never a promise of any kind)",
        [TextKeys.RepeatChoice] = "he does not seem to get what he needs: ask kindly whether he wants the office's services or someone from the office (two buttons follow your sentence)",
        [TextKeys.AboutHazem] = "say who you are: the digital assistant of the office, not a person",
        [TextKeys.OffTopic] = "say politely that this is outside what a law office does, and that you are here for the office's services (v1.97: a kind word to you, «بحبك»، «وحشتني», is thanked warmly in a few words first, never answered with love back and never scolded)",
        [TextKeys.Thanks] = "answer his thanks warmly and briefly",
        // v1.45 (TASK 18 §3.3): the answers to his questions and the offer, so a question gets its answer, in one message
        [TextKeys.AboutLawyer] = "answer what he asked about the lawyer, from the text and the office facts (who he is; every consultation is with him himself)",
        [TextKeys.ConsultationOffer] = "offer a consultation with the lawyer, by phone or video or at the office, with the prices given",
        // v1.49: with the urgent call's line (said once a day): its price and when the lawyer calls are kept to the letter (Locked)
        [TextKeys.ConsultationOfferUrgentDay] = "offer a consultation with the lawyer, by phone or video or at the office, with the prices given; then say that if it is urgent there is an urgent phone consultation, its price, and that the lawyer calls within minutes if he is free",
        [TextKeys.ConsultationOfferUrgentNight] = "offer a consultation with the lawyer, by phone or video or at the office, with the prices given; then say that if it is urgent there is an urgent phone consultation, its price, and that the lawyer calls when the working hours start at the time given",
        [TextKeys.CaseOffer] = "tell him the lawyer first hears his matter in a consultation and then sets the fees, and offer the consultation with the prices given",
        [TextKeys.OfficeHowToBook] = "tell him how booking goes",
        [TextKeys.OfficeRefund] = "tell him the refund rule",
        [TextKeys.OfficeFeePolicy] = "tell him how the fees of a case are set",
        // v1.62: also a change he asks for in a booking he has paid for: said back, and the office answers him here (never «done»)
        [TextKeys.ServiceCheck] = "tell him the office will answer him here on whether it does this; if he asked to change something in his booking (for example the witnesses), say back in a few words what he wants changed, and that the office will answer him here (never that it is changed, never a price)",
        // v1.48: the office facts answer many of these («هقابل المستشار نفسه؟»): from them, and from_facts true; otherwise as v1.46
        [TextKeys.ServiceDetail] = "if the OFFICE FACTS answer his question, answer it from them only (from_facts true, and say nothing about the office answering); otherwise tell him his question reached the office and they will answer it here (from_facts false, never the answer yourself)",
        // v1.76: one short question back, the meanings as given (none added, none answered)
        [TextKeys.AskWhichMeaning] = "ask him, in one short and kind question, which of the meanings in the approved text he means (only those meanings, none added; never answer any of them, no promise, no price)",
        [TextKeys.OfficePrivacy] = "reassure him that everything he tells the office stays private: the office never discloses its clients' secrets (nothing else: no prices, no question)",
        // v1.53 (phase 2): anything no approved text answers, from the office facts and «دليل التعامل» only
        [TextKeys.FreeAnswer] = "answer what he just wrote, in one short message, as the office's receptionist would, following «دليل التعامل»: from the office facts only; something the facts do not answer, say kindly the lawyer explains it in the consultation (never when, never any legal information); if he only chats, a short kind answer",
        // v1.52 (phase 1)
        [TextKeys.NoPressure] = "answer what he just wrote in one short kind sentence, following «دليل التعامل» (if he asked for a discount or instalments: the price is fixed and that is the office's decision; if he is leaving or only asking: nothing more), then tell him there is no pressure and he can write here any time (no offer, no question)",
        [TextKeys.PriceObjection] = "show him you understand the price matters; the value from the text only (the lawyer himself; the fee counts towards a case's fees) and the cheaper way it names; never a discount; the door open, no pushing",
        [TextKeys.AskCallApp] = "ask where the lawyer should call him: WhatsApp or FaceTime (two buttons follow your sentence) (if his last message already answered this in words you did not take, never say it is registered or done: say you did not catch it and ask again, with the choices)",
        [TextKeys.AskCallAppPhone] = "ask where the lawyer should call him at his appointment: WhatsApp, FaceTime, or a normal phone call from the office's number (three buttons follow your sentence) (if his last message already answered this in words you did not take, never say it is registered or done: say you did not catch it and ask again, with the choices)",
        [TextKeys.BookingStepAgain] = "ask him kindly to pick from the choices below, or to write the day and time that suit him (the choices follow your sentence); never say a choice of his is registered or done: it was not taken",
        [TextKeys.BookingCallAgain] = "tell him kindly that the free times show right after he picks where the lawyer should call him, and ask him to pick it from the buttons below (they follow your sentence); never say a choice of his is registered or done: it was not taken",
        [TextKeys.BookingChooseSlot] = "ask him to pick the time that suits him from the list (the list follows your sentence) (if his last message already answered this in words you did not take, never say it is registered or done: say you did not catch it and ask again, with the choices)",
        // v1.68 (the owner's test: «بكرة الساعة 10 الصبح» was held, and the writer asked him for a time again): the name question
        // after a hold goes as approved, never in the writer's words
        // v1.48: the office already has his request (the handoff is done): a statement, never a question back to him
        [TextKeys.HumanRequest] = "tell him it is done: the office has his request to talk to someone, and someone will answer him here (a statement, never a question)",
        [TextKeys.NoPersonalNumber] = "say kindly the lawyer's personal number is not given out; he can book a consultation with the lawyer himself, or talk to someone from the office (two buttons follow your sentence)",
        // v1.45 (the owner: «اه»): the price he asked and the legal refusal join the next step in one message; their prices are
        // kept to the letter and the refusal always says the lawyer answers it in the consultation (Locked, MustSay)
        [TextKeys.LegalQuestion] = "say kindly that the lawyer himself answers this in the consultation (never any legal information)",
        [TextKeys.UrgentPrice] = "tell him the urgent consultation's price and length",
        [TextKeys.PriceDocumentReview] = "tell him the price of reviewing a contract or papers, and that the lawyer sets the final price before payment",
        [TextKeys.PriceContractDrafting] = "tell him the starting price of drafting a contract, and that the lawyer sets the final price",
        [TextKeys.PriceFormalNotice] = "tell him the price of a formal notice",
        // v1.111 (Ahmed Amin's chat: «عقد ايجار» under the drafting text got it again, word for word): a written service's text
        // answers what he asked about it (its price kept to the letter), and the button under it, when there is one, starts it
        [TextKeys.DocumentReviewRequest] = "tell him the price of reviewing a contract as given, and ask him to send the contract here (when a button follows your sentence, it starts the request; never say it is started)",
        [TextKeys.ContractDraftingRequest] = "tell him drafting a contract starts from the price given, depending on its kind, and ask him for any details or papers he has (when a button follows your sentence, it starts the request; never say it is started)",
        [TextKeys.FormalNoticeRequest] = "tell him the formal notice's price as given, and ask him for the papers he has (when a button follows your sentence, it starts the request; never say it is started)",
        [TextKeys.PriceUrf] = "tell him the Urfi contract's prices",
        [TextKeys.WrittenOpinion] = "tell him a written opinion comes after the consultation and its price",
        [TextKeys.PriceCaseRepresentation] = "tell him the lawyer sets a case's fees after hearing the matter (never a number for them)",
    };

    /// <summary>hazem.settings: the office's address and hours answered with a sentence for his question (v1.61), off by default.</summary>
    public const string InfoSwitchKey = "hazem.info_writer";

    /// <summary>
    /// v1.61 (the owner's chat: «ليكم فرع في اسكندريه» got the address again): these texts stay fixed (the address, the map, the
    /// week), and with the switch on, when they are the only thing the turn says, the writer adds ONE sentence before them that
    /// answers what he asked. The code puts the approved text after the sentence, to the letter.
    /// </summary>
    private static readonly HashSet<string> TailKeys = [TextKeys.OfficeAddress, TextKeys.OfficeHours];

    private const string TailPurpose = "answer what he asked about the office in ONE short sentence from the OFFICE FACTS (for example whether there is another branch, or a day it is open); if he only asked for the address or the hours plainly, one short lead-in such as «تفضل 👇». The approved text (the address, the map, the hours) is added by the system right after your sentence, exactly as written: NEVER write the address, the hours, a link or a number yourself, and ask nothing";

    /// <summary>v1.45: texts that only follow another one in the same message (never the message's main purpose).</summary>
    private static readonly HashSet<string> AddOns = [TextKeys.SituationAskTopic];

    /// <summary>v1.48: words that send his question to the office (not said with an answer from the facts).</summary>
    private static readonly string[] OfficeWords = ["هوصّله", "هوصله", "ويردوا", "هيردوا", "هسأل المكتب", "هبلّغ", "هبلغ"];

    /// <summary>
    /// v1.112: what says his question went to the office (the approved «سؤال حضرتك وصل للمكتب، وهيردوا عليك هنا»,
    /// «هوصّلها للمستشار»), with the words above.
    /// </summary>
    private static readonly string[] ReachedOffice = ["للمكتب", "للمستشار", "المكتب هيرد", "هوصّل", "هوصل"];

    /// <summary>v1.112: the reply tells him the office will answer (his question is the office's: a task is kept for it).</summary>
    public static bool SaysOfficeAnswers(string reply) =>
        OfficeWords.Concat(ReachedOffice).Any(w => reply.Contains(w, StringComparison.Ordinal));

    /// <summary>v1.45: texts whose numbers (the price he asked) must all be in the written message.</summary>
    private static readonly HashSet<string> Locked =
    [
        TextKeys.UrgentPrice, TextKeys.PriceDocumentReview, TextKeys.PriceContractDrafting, TextKeys.PriceFormalNotice, TextKeys.PriceUrf,
        TextKeys.WrittenOpinion, TextKeys.ConsultationOfferUrgentDay, TextKeys.ConsultationOfferUrgentNight,
        TextKeys.DocumentReviewRequest, TextKeys.ContractDraftingRequest, TextKeys.FormalNoticeRequest, // v1.111
    ];

    /// <summary>
    /// v1.111 (the forbidden rule 2, led by the AI's reading): the whole answer is what he got from Hazem last time and he has
    /// written back, so the same step is said anew: what he wrote is answered first.
    /// </summary>
    private const string RepeatPurpose = "he got this very answer from you in your last message and has just written back (see the chat): FIRST answer what he just wrote, in a few words (if he gave a detail, say it back so he knows it was understood); THEN say the same next step in NEW words, shorter; never reuse the sentences of your last message";

    /// <summary>v1.45 (TASK 18 §3.2): the texts of «حقايق المكتب», in the order the writer reads them.</summary>
    public static readonly string[] FactKeys = [TextKeys.OfficeFacts, TextKeys.OfficeFactsMore, TextKeys.OfficeFactsOther];

    /// <summary>The greeting answered in kind (B-01.6, «وعليكم السلام»…) joins the written sentence it opens.</summary>
    private const string GreetPrefix = "greet_";

    public static bool MayWrite(string key) => Purposes.ContainsKey(key) || key.StartsWith(GreetPrefix, StringComparison.Ordinal);

    /// <summary>
    /// v1.66 (the owner's test: «موبايلي عادي» under the call buttons got «تمام يا فندم، فاهم إن موبايلك عادي» while nothing was
    /// taken, then the same question): a question of choices asked AGAIN goes as approved, never in the writer's words, so it can
    /// never say a choice is registered.
    /// </summary>
    private static readonly HashSet<string> ChoiceQuestions =
        [TextKeys.AskCallApp, TextKeys.AskCallAppPhone, TextKeys.BookingStepAgain, TextKeys.BookingCallAgain, TextKeys.BookingChooseSlot];

    /// <summary>v1.111: a question of choices the flow asks again on purpose (v1.66): told again as approved, never a repeat.</summary>
    public static bool IsChoiceQuestion(string key) => ChoiceQuestions.Contains(key);

    /// <summary>The turn's answer with its first run of everyday texts said by the writer, and what became of it.</summary>
    public sealed record Rewritten(ReplyComposer.Composed Composed, WrittenReply? Written, IReadOnlyList<Office.Application.Costs.AiUsage>? Usage = null);

    /// <summary>
    /// The first run of consecutive actions whose texts may be written (a buttons message only at its end) becomes one
    /// message in the writer's words: the first action's key, the last one's buttons. The check fails, the writer is down or
    /// slow → the turn goes exactly as composed. Nothing to write → unchanged, no call.
    /// </summary>
    public static async Task<Rewritten> RewriteAsync(ReplyComposer.Composed composed, IReplyWriter writer, IConversationHistory history,
        Turn turn, string call, HazemSettings settings, CancellationToken ct, string facts = "", string? nameGender = null,
        IReplyReviewer? reviewer = null, IReadOnlyCollection<string>? lastReplyKeys = null, bool repeated = false)
    {
        var lines = (await history.RecentAsync(turn.WaId, HistoryTurns, ct)).ToList();
        if (AiInput.Build(turn) is { } now)
        {
            lines.Add(new ChatLine(true, now));
        }

        var client = ClientGender.Of(nameGender, lines);
        var r = await WriteRunAsync(composed, writer, turn, call, settings, ct, facts, lines, client, reviewer, lastReplyKeys, repeated);
        if (client != ClientGender.Woman)
        {
            return r;
        }

        // v1.45 (TASK 18 §3.4): to a woman, the approved texts in her forms («حوّلي»، «اختاري»); the written one already is
        var writtenKey = r.Written?.Text is not null ? r.Written.IdempotencyKey : null;
        var actions = r.Composed.Actions
            .Select(a => a.Text is { } t && a.IdempotencyKey != writtenKey ? a with { Text = ClientGender.Feminine(t) } : a).ToList();
        return r with { Composed = new ReplyComposer.Composed(actions, r.Composed.Records, r.Composed.Skipped) };
    }

    private static async Task<Rewritten> WriteRunAsync(ReplyComposer.Composed composed, IReplyWriter writer, Turn turn, string call,
        HazemSettings settings, CancellationToken ct, string facts, List<ChatLine> lines, string client, IReplyReviewer? reviewer = null,
        IReadOnlyCollection<string>? lastReplyKeys = null, bool repeated = false)
    {
        var keyOf = composed.Records.GroupBy(r => r.IdempotencyKey).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal);
        // v1.61: the address and the hours join the writable texts only when nothing else of the turn is written
        var tailOn = settings.Flag(InfoSwitchKey) && !composed.Records.Any(r => MayWrite(r.Key));
        bool Has(string k) => Purposes.ContainsKey(k) || tailOn && TailKeys.Contains(k);
        int start = -1, end = -1;
        for (var i = 0; i < composed.Actions.Count; i++)
        {
            var a = composed.Actions[i];
            var ok = keyOf.TryGetValue(a.IdempotencyKey, out var k) && (MayWrite(k) || tailOn && TailKeys.Contains(k))
                     && !(lastReplyKeys is not null && ChoiceQuestions.Contains(k) && lastReplyKeys.Contains(k))
                     && (a.Type == ActionType.SendText || a.Type == ActionType.SendInteractive);
            if (!ok)
            {
                if (start >= 0)
                {
                    break;
                }

                continue;
            }

            start = start < 0 ? i : start;
            end = i;
            if (a.Type == ActionType.SendInteractive)
            {
                break; // buttons close the run
            }
        }

        if (start < 0)
        {
            return new Rewritten(composed, null);
        }

        var run = composed.Actions.Skip(start).Take(end - start + 1).ToList();
        // The run's main text: its last one that has a purpose (a greeting in kind only opens it).
        // v1.45: an add-on («لو حابب تكتب الموضوع…») never takes the main text's place; the writer is told every purpose.
        var mainKey = run.Select(a => keyOf[a.IdempotencyKey]).LastOrDefault(k => Has(k) && !AddOns.Contains(k))
                      ?? run.Select(a => keyOf[a.IdempotencyKey]).LastOrDefault(Has);
        if (mainKey is null)
        {
            return new Rewritten(composed, null); // a greeting in kind alone stays as approved
        }

        var approved = string.Join("\n", run.Select(a => a.Text));
        var previous = lines.LastOrDefault(l => !l.FromClient)?.Text;
        var purpose = string.Join("; then ", run.Select(a => keyOf[a.IdempotencyKey]).Where(Has).Select(k => Purposes.TryGetValue(k, out var p) ? p : TailPurpose).Distinct());
        if (repeated)
        {
            purpose = RepeatPurpose + ". The step: " + purpose; // v1.111
        }
        var request = new WriteRequest(purpose, approved, call.Trim(), lines)
        {
            Facts = facts, Client = client,
            Before = string.Join("\n", composed.Actions.Take(start).Select(a => a.Text).Where(t => t is { Length: > 0 })),
            After = string.Join("\n", composed.Actions.Skip(end + 1).Select(a => a.Text).Where(t => t is { Length: > 0 })), // v1.112
        };
        // v1.45 (the owner): a price the client asked goes out to the letter, and the legal refusal always says the lawyer
        // answers it in the consultation; otherwise the approved texts go as they are
        var keys = run.Select(a => keyOf[a.IdempotencyKey]).ToList();
        // v1.111: said anew, the price he got word for word last time may stay out (any number said is still one given)
        var kept = repeated ? new HashSet<string>(StringComparer.Ordinal)
            : run.Where(a => Locked.Contains(keyOf[a.IdempotencyKey])).SelectMany(a => ReplyGuard.Numbers(a.Text ?? "")).ToHashSet(StringComparer.Ordinal);
        var understanding = settings.Flag(UnderstandingV2.SwitchKey);

        // v1.58: every AI call of this reply (the writer, its retry, the reviewer) is counted
        var usage = new List<Office.Application.Costs.AiUsage>();
        void Note(WriterOutcome o)
        {
            if (o.Tokens is { } t)
            {
                usage.Add(new Office.Application.Costs.AiUsage(Office.Application.Costs.AiUsageKind.Write, o.Model, t, o.LatencyMs));
            }
        }

        // v1.60: the numbers a refused reply left out, named to the writer on the retry (not just «it dropped the price»)
        string? detail = null;

        // every check a written reply goes through (null: it may go; else why not)
        async Task<string?> CheckAsync(WriteRequest asked, WriterOutcome o)
        {
            detail = null;
            var problem = o.Reply is null ? o.FailureReason ?? WriterOutcome.Error : ReplyGuard.Problem(o.Reply, asked, previous);
            if (problem is null && kept.Count > 0 && kept.Except(ReplyGuard.Numbers(o.Reply!)).ToList() is { Count: > 0 } lost)
            {
                problem = "price_dropped";
                detail = string.Join("، ", lost);
            }

            // v1.111: said anew, it never carries his last message whole (a «تمام 👍» put in front of the same words)
            if (problem is null && repeated && previous is not null && ReplyGuard.HoldsWhole(o.Reply!, previous))
            {
                problem = "same_as_previous";
            }

            if (problem is null && keys.Contains(TextKeys.LegalQuestion)
                && !(o.Reply!.Contains("المستشار", StringComparison.Ordinal) && o.Reply.Contains("استشار", StringComparison.Ordinal)))
            {
                problem = "refusal_dropped";
            }

            // v1.48: the handoff is done when this goes out; a question back («تمام كده؟») would let him think it is not
            if (problem is null && mainKey == TextKeys.HumanRequest && (o.Reply!.Contains('؟') || o.Reply.Contains('?')))
            {
                problem = "asked_back";
            }

            // v1.48: answered from the facts, it never also says it goes to the office (no task will be made for it)
            if (problem is null && o.FromFacts && keys.Contains(TextKeys.ServiceDetail)
                && OfficeWords.Any(w => o.Reply!.Contains(w, StringComparison.Ordinal)))
            {
                problem = "facts_and_office";
            }

            // v1.112 (Ahmed Amin's chat, 2026-11-14 10:10: «إيه البيانات اللي محتاجينها مني؟» got a list of papers no office fact
            // gave, and the office a task to answer it all the same; the owner: «اعمل كدا»): a question the facts do not answer is
            // the office's. The reply says it reached the office (its task is kept), never the answer itself.
            if (problem is null && !o.FromFacts && keys.Contains(TextKeys.ServiceDetail) && !SaysOfficeAnswers(o.Reply!))
            {
                problem = "answered_alone";
            }

            if (problem is null && mainKey == TextKeys.SituationReview
                && (o.Reply!.Contains("متأكد", StringComparison.Ordinal) || o.Reply.Contains("اتأكد", StringComparison.Ordinal)))
            {
                problem = "said_confirmed"; // v1.45: the transfer is still under the office's review
            }

            // v1.79 (the sweep: «هسجلها FaceTime» and «تحب أسجلك على ميعاد الساعة 1؟» while the code registered nothing and showed
            // no time): a reply never says something is (or will be) registered or booked unless the approved text says it
            if (problem is null && ReplyGuard.SaysBooked(o.Reply!) && !ReplyGuard.SaysBooked(approved))
            {
                problem = "said_booked";
            }

            // v1.70 (Nehad's chat: «وكلامك مع المكتب بيفضل سري» under «ابعت صورة التحويل»): privacy is said only where it belongs,
            // when he spoke of it, the approved text says it, or the purpose asks for that comfort
            if (problem is null && ReplyGuard.SpeaksOfPrivacy(o.Reply!) && !ReplyGuard.SpeaksOfPrivacy(approved)
                && !purpose.Contains("private", StringComparison.Ordinal)
                && !lines.Where(l => l.FromClient).TakeLast(2).Any(l => ReplyGuard.SpeaksOfPrivacy(l.Text) || ReplyGuard.AsksWhoKnows(l.Text)))
            {
                problem = "privacy_unasked";
            }

            // v1.61: the sentence before the address never says the address (or the hours) itself: the code adds them
            if (problem is null && tailOn && TailKeys.Contains(mainKey) && ReplyGuard.SharesFourWords(o.Reply!, approved))
            {
                problem = "tail_repeated";
            }

            // v1.53 (B-34, layer 4): a free answer is also read for its meaning (a promise, the law, a fact not given, harm);
            // no reviewer, or it cannot answer → the reply never goes. v1.54: with understanding v2 on, EVERY written reply is
            // read; the approved text it rewrites counts as given, so its prices and steps are no «fact not given».
            if (problem is null && (keys.Contains(TextKeys.FreeAnswer) || understanding))
            {
                problem = reviewer is null
                    ? ReplyReview.Prefix + ReplyReview.Unavailable + "_none"
                    : await reviewer.ProblemAsync(new ReviewRequest(o.Reply!.Trim(), facts + "\nالنص المعتمد (مسموح بكل اللي فيه):\n" + approved, lines) { Usage = usage },
                        settings, ct) is { } found
                        ? ReplyReview.Prefix + found
                        : null;
            }

            return problem;
        }

        // v1.99: every written try that was refused, kept with the reply (never sent) so the office can see why
        var refused = new List<RefusedDraft>();
        void KeepRefused(string? why, WriterOutcome o)
        {
            if (why is not null && o.Reply is { } text && text.Trim() is { Length: > 0 } draft)
            {
                refused.Add(new RefusedDraft(why, draft));
            }
        }

        var outcome = await writer.WriteAsync(request, settings, ct);
        Note(outcome);
        var problem = await CheckAsync(request, outcome);
        KeepRefused(problem, outcome);
        // v1.56: refused for something the writer can change → once more with the reason fed back, then the approved words
        var retried = false;
        if (problem is not null && outcome.Reply is not null && understanding && ReplyRetry.Allows(problem))
        {
            var again = request with { Feedback = ReplyRetry.Feedback(problem, outcome.Reply, detail) };
            var second = await writer.WriteAsync(again, settings, ct);
            Note(second);
            if (second.Reply is not null)
            {
                retried = true;
                outcome = second with { LatencyMs = outcome.LatencyMs + second.LatencyMs };
                problem = await CheckAsync(again, second);
                KeepRefused(problem, second);
            }
        }

        var first = run[0];
        var written = new WrittenReply(first.IdempotencyKey, mainKey, problem is null ? outcome.Reply!.Trim() : null, problem ?? WrittenReply.Passed,
            outcome.Model, retried ? outcome.PromptVersion + "+retry" : outcome.PromptVersion, outcome.LatencyMs, outcome.InputTokens, outcome.OutputTokens)
        {
            FromFacts = problem is null && outcome.FromFacts && keys.Contains(TextKeys.ServiceDetail),
            Refused = refused,
        };
        if (problem is not null)
        {
            return new Rewritten(composed, written, usage);
        }

        var last = run[^1];
        var merged = first with
        {
            Type = last.Type,
            Text = tailOn && TailKeys.Contains(mainKey) ? written.Text + "\n" + approved : written.Text,
            Interactive = last.Interactive,
        };
        var dropped = run.Skip(1).Select(a => a.IdempotencyKey).ToHashSet(StringComparer.Ordinal);
        var actions = composed.Actions.Where(a => !dropped.Contains(a.IdempotencyKey)).Select(a => a.IdempotencyKey == first.IdempotencyKey ? merged : a).ToList();
        // One record for the merged message: the main text's key and version under the first action's key.
        var main = composed.Records.First(r => r.Key == mainKey && run.Any(a => a.IdempotencyKey == r.IdempotencyKey));
        var records = composed.Records.Where(r => !run.Any(a => a.IdempotencyKey == r.IdempotencyKey)).ToList();
        records.Insert(composed.Records.TakeWhile(r => r.IdempotencyKey != first.IdempotencyKey).Count(), main with { IdempotencyKey = first.IdempotencyKey, Part = 0 });
        return new Rewritten(new ReplyComposer.Composed(actions, records, composed.Skipped), written, usage);
    }
}
