using Office.Application.CaseStatus;
using Office.Application.Conversations;
using Office.Application.Responders;
using Office.Application.Texts;
using Office.Application.Turns;
using Office.Application.Understanding;

namespace Office.UnitTests;

/// <summary>
/// DECISIONS v1.121 (B-04.1): «قضيتي وصلت لإيه» from Watheq. The client proves who he is by code (his digits never reach the AI),
/// every word he reads is an approved text filled with Watheq's values, and the AI only says a «أخرى» decision, held by code.
/// </summary>
public sealed class CaseStatusRulesTests
{
    [Theory]
    [InlineData("2375", "2375")]
    [InlineData("آخر 4 أرقام ٢٣٧٥", "2375")]
    [InlineData("29001011234567", "4567")] // the whole national ID: its last 4
    [InlineData("237", null)]
    [InlineData("مش فاكر", null)]
    [InlineData("مواليد 1990 وآخره 2375", null)] // two numbers that may be them: asked again, never guessed (the review, 2026-12-15)
    public void The_last_4_digits_are_read_by_code(string words, string? expected) =>
        Assert.Equal(expected, CaseInput.Last4(CaseInput.Runs(words)));

    [Theory]
    [InlineData("2", 2)] // its place in the list
    [InlineData("رقم 2", 2)]
    [InlineData("1520", 1)] // its own number, as «اكتب رقمها» may be read (the review, 2026-12-15)
    [InlineData("قضية رقم 1520 لسنة 2026", 1)]
    [InlineData("0003", 2)] // the file's number
    [InlineData("2026", 0)] // every case's year: more than one
    [InlineData("9999", 0)]
    public void A_case_is_picked_by_its_place_or_its_own_number(string words, int place)
    {
        WatheqCase[] cases =
        [
            Case("adjourned"),
            Case(null, number: null, court: null) with { CaseId = "c2", FileNumber = "WTQ-2026-0003" },
            Case(null, number: null, court: null) with { CaseId = "c3", FileNumber = "WTQ-2026-0004" },
        ];
        Assert.Equal(place, CaseInput.Picked(words, cases));
    }

    [Theory]
    [InlineData("01000000000 2375", "01000000000", "2375")]
    [InlineData("رقمي 010 0000 0000\nوالرقم القومي 2375", "01000000000", "2375")]
    [InlineData("+201000000000 - ٢٣٧٥", "01000000000", "2375")]
    [InlineData("01000000000", "01000000000", null)] // the phone's own digits never count as the 4
    [InlineData("2375", null, null)]
    public void A_hidden_number_s_phone_and_digits_are_read_apart(string words, string? phone, string? last4)
    {
        Assert.Equal(phone, CaseInput.Phone(words));
        Assert.Equal(last4, phone is null ? null : CaseInput.Last4Beside(words, phone));
    }

    [Theory]
    [InlineData("أكلم المحامي", true)]
    [InlineData("«اكلم المحامي»", true)]
    [InlineData("عايز اكلم المحامي.", true)]
    [InlineData("اكلم المحامي في موضوع الميراث", false)] // more words: the AI reads them
    [InlineData("المحامي", false)]
    public void Talk_to_the_lawyer_is_read_by_code_only_alone(string words, bool expected) =>
        Assert.Equal(expected, CaseInput.IsTalkToLawyer(new Turn("t", "201000000088", null,
            [new IncomingMessage("w", MessageType.Text, words, null, null)])));

    [Fact]
    public void The_AI_is_sent_no_number_and_no_date()
    {
        var (masked, values) = DecisionMask.Mask("قررت المحكمة إلزام المدعى عليه بسداد مبلغ 15000 جنيه خلال 30 يوماً من 10/1/2027");
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Replace(masked, @"\{(رقم|تاريخ)\d+\}", ""), char.IsDigit);
        Assert.Equal("قررت المحكمة إلزام المدعى عليه بسداد مبلغ {رقم1} جنيه خلال {رقم2} يوماً من {تاريخ1}", masked);
        Assert.Equal("15000", values["{رقم1}"]);
        Assert.Equal("10/1/2027", values["{تاريخ1}"]);
    }

    [Fact]
    public void Watheq_s_live_other_decision_reaches_the_AI_with_no_number()
    {
        // Watheq's test data (WTQ-2026-0004, 2026-12-15): another case's number and the next date.
        var (masked, values) = DecisionMask.Mask("قررت المحكمة ضم الدعوى للدعوى رقم 450 لسنة 2026 للارتباط، وحددت جلسة 20/1/2027 لنظرهما معاً");
        Assert.Equal("قررت المحكمة ضم الدعوى للدعوى رقم {رقم1} لسنة {رقم2} للارتباط، وحددت جلسة {تاريخ1} لنظرهما معاً", masked);
        Assert.Equal(("450", "2026", "20/1/2027"), (values["{رقم1}"], values["{رقم2}"], values["{تاريخ1}"]));
        Assert.Null(DecisionMask.Restore("المحكمة ضمت القضية لقضية تانية رقم {رقم1} لسنة {رقم2}.", values)); // the date dropped
        Assert.Equal("المحكمة ضمت القضية لقضية رقم 450 لسنة 2026، والجلسة يوم 20/1/2027.",
            DecisionMask.Restore("المحكمة ضمت القضية لقضية رقم {رقم1} لسنة {رقم2}، والجلسة يوم {تاريخ1}.", values));
    }

    [Fact]
    public void The_line_comes_back_with_the_values_only_when_it_kept_every_placeholder()
    {
        var (_, values) = DecisionMask.Mask("بسداد 15000 جنيه خلال 30 يوما من 10/1/2027");
        Assert.Equal("المحكمة طلبت دفع 15000 جنيه خلال 30 يوم من 10/1/2027.",
            DecisionMask.Restore("المحكمة طلبت دفع {رقم1} جنيه خلال {رقم2} يوم من {تاريخ1}.", values));
        Assert.Null(DecisionMask.Restore("المحكمة طلبت دفع {رقم1} جنيه.", values)); // a value dropped
        Assert.Null(DecisionMask.Restore("دفع {رقم1} خلال {رقم2} من {تاريخ1} أو {رقم3}", values)); // one made up
        Assert.Null(DecisionMask.Restore("دفع {رقم1} خلال 30 يوم من {تاريخ1} {رقم2}", values)); // a digit of its own
        Assert.Null(DecisionMask.Restore("{رقم1}\n{رقم2}\n{تاريخ1}", values)); // three lines
        Assert.Null(DecisionMask.Restore("", values));
    }

    private static Dictionary<string, ApprovedText> Texts() => V121Texts.All.ToDictionary(kv => kv.Key, kv => new ApprovedText(kv.Key, 1, kv.Value, 300, true));

    private static WatheqCase Case(string? decision, string? next = null, string? time = null, string? requirements = null,
        bool suggest = false, string? text = null, string? number = "رقم 1520 لسنة 2026", string? court = "محكمة القاهرة الجديدة الابتدائية") =>
        new("c1", "WTQ-2026-0001", number, court,
            decision is null ? null : new LastHearing("2026-12-09", decision, text, suggest),
            null, next is null ? null : new NextHearing(next, time, requirements));

    [Fact]
    public void An_adjourned_case_says_its_next_session_and_what_is_needed()
    {
        var said = CaseReply.Render(Case("adjourned", "2027-01-10", "09:00", "تقديم أصل عقد البيع", suggest: true), Texts(), null);
        Assert.Equal(
            "قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\n" +
            "اتأجلت لجلسة يوم الأحد 10/1/2027 الساعة 9 الصبح.\nفي الجلسة الجاية: تقديم أصل عقد البيع\n" +
            "لو حابب تعرف الخطوة الجاية وإيه الحلول المتاحة، اكتب «أكلم المحامي» وهنوصّلك بيه.", said);
    }

    [Theory]
    [InlineData("reserved_for_judgment", "اتحجزت للحكم، والحكم هيصدر يوم الأحد 10/1/2027.")]
    [InlineData("referred_to_expert", "اتحالت للخبير، وجلسة الخبير يوم الأحد 10/1/2027.")]
    [InlineData("reopened_for_pleading", "المحكمة رجّعت القضية للمرافعة، والجلسة الجاية يوم الأحد 10/1/2027.")]
    [InlineData("judgment", "صدر الحكم في القضية.")]
    [InlineData("struck_off", "القضية اتشطبت.")]
    [InlineData("stayed", "المحكمة وقفت نظر الدعوى مؤقتاً.")]
    [InlineData("transferred", "المحكمة اتحكمت بعدم اختصاصها، والقضية اتحالت لمحكمة تانية. هنبلّغك بميعاد الجلسة الجديدة أول ما يتحدد.")]
    [InlineData("other", "اتسجّل قرار في جلستك. للتفاصيل اكتب أكلم المحامي")] // no line from the AI: the fallback
    [InlineData("something_new", "اتسجّل قرار في جلستك. للتفاصيل اكتب أكلم المحامي")]
    public void Each_decision_has_its_one_line(string decision, string line) =>
        Assert.Equal(line, CaseReply.Render(Case(decision, "2027-01-10"), Texts(), null).Split('\n')[2]);

    [Fact]
    public void A_case_reserved_for_judgment_says_nothing_due_at_the_hearing()
    {
        // Watheq's live data: 0003, «النطق بالحكم» due on the judgment's day (the court's, not the client's). The owner: «اعمل الاتنين».
        Assert.Equal("ملف رقم WTQ-2026-0003\nجلسة يوم الأربع 9/12/2026:\nاتحجزت للحكم، والحكم هيصدر يوم الأحد 10/1/2027.",
            CaseReply.Render(Case("reserved_for_judgment", "2027-01-10", null, "النطق بالحكم", number: null, court: null) with { FileNumber = "WTQ-2026-0003" },
                Texts(), null));
    }

    [Fact]
    public void A_decision_that_needs_a_next_date_without_one_falls_back() =>
        Assert.EndsWith("اتسجّل قرار في جلستك. للتفاصيل اكتب أكلم المحامي", CaseReply.Render(Case("reserved_for_judgment"), Texts(), null));

    [Fact]
    public void The_other_decision_s_line_is_the_AI_s_when_it_passed()
    {
        var said = CaseReply.Render(Case("other", text: "x"), Texts(), "المحكمة طلبت مستند زيادة.");
        Assert.Contains("المحكمة طلبت مستند زيادة.", said);
    }

    [Fact]
    public void A_case_awaiting_its_decision_says_so()
    {
        var c = Case("adjourned", "2027-01-10") with { AwaitingDecision = new AwaitingDecision("2026-12-14") };
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\n" +
                     "جلستك كانت يوم الاتنين 14/12/2026، والقرار لسه ماتسجّلش. اسأل تاني بكرة، أو اكتب أكلم المحامي",
            CaseReply.Render(c, Texts(), null));
    }

    [Fact]
    public void A_case_with_no_session_and_no_number_is_named_by_its_file()
    {
        Assert.Equal("ملف رقم WTQ-2026-0004\nمفيش جلسة متسجلة للقضية دي لسه. لو حابب تعرف أكتر، اكتب «أكلم المحامي».",
            CaseReply.Render(Case(null, number: null, court: null) with { FileNumber = "WTQ-2026-0004" }, Texts(), null));
    }

    [Fact]
    public void A_case_with_only_a_next_session_says_it()
    {
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nالجلسة الجاية يوم الأربع 16/12/2026 الساعة 9 الصبح.\nفي الجلسة الجاية: تقديم أصل عقد البيع",
            CaseReply.Render(Case(null, "2026-12-16", "09:00", "تقديم أصل عقد البيع"), Texts(), null));
    }

    [Fact]
    public void A_value_of_watheq_never_opens_a_slot()
    {
        var said = CaseReply.Render(Case("adjourned", "2027-01-10", null, "تقديم [أصل] {{العقد}}"), Texts(), null);
        Assert.False(TextRenderer.HasOpenSlot(said));
    }

    [Fact]
    public void The_switch_and_every_text_are_needed()
    {
        var texts = Texts();
        var on = new HazemSettings(new Dictionary<string, string> { [CaseStatusDesk.SwitchKey] = "true" });
        Assert.True(CaseStatusDesk.On(on, texts));
        Assert.False(CaseStatusDesk.On(new HazemSettings(new Dictionary<string, string>()), texts));
        texts[CaseTexts.Judgment] = texts[CaseTexts.Judgment] with { Active = false };
        Assert.False(CaseStatusDesk.On(on, texts));
    }
}

/// <summary>The draft texts of migration 0093, word for word (the tests read the real wording).</summary>
internal static class V121Texts
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        [CaseTexts.AskLast4] = "عشان أقولك آخر أخبار قضيتك، اكتبلي آخر 4 أرقام من الرقم القومي بتاعك 🔒",
        [CaseTexts.AskLast4Again] = "محتاج آخر 4 أرقام بس من الرقم القومي، أرقام من غير حروف 🙏",
        [CaseTexts.AskPhone] = "عشان أقولك آخر أخبار قضيتك، اكتبلي رقم الموبايل المسجل عند المكتب، وآخر 4 أرقام من الرقم القومي بتاعك 🔒",
        [CaseTexts.AskPhoneAgain] = "محتاج رقم الموبايل المسجل عند المكتب (11 رقم)، وآخر 4 أرقام من الرقم القومي، في نفس الرسالة 🙏",
        [CaseTexts.NoMatch] = "البيانات دي مش مطابقة للي عند المكتب. فاضل {{left}}، اكتبها تاني.",
        [CaseTexts.NoTries] = "معلش، مقدرتش أتأكد من البيانات. لو حابب، اكتب «أكلم المحامي» وهنوصّلك بالمكتب.",
        [CaseTexts.Locked] = "المحاولات خلصت. تقدر تحاول تاني بعد {{minutes}} دقيقة، أو اكتب «أكلم المحامي».",
        [CaseTexts.Ambiguous] = "برجاء التواصل مع المكتب مباشرة.",
        [CaseTexts.NoCases] = "مفيش قضايا متسجلة لحضرتك عندنا دلوقتي. لو حابب تعرف أكتر، اكتب «أكلم المحامي».",
        [CaseTexts.Which] = "تقصد أنهي قضية؟ اختار من القايمة أو اكتب رقمها:\n{{cases}}",
        [CaseTexts.ListButton] = "القضايا",
        [CaseTexts.Reply] = "{{cases}}",
        [CaseTexts.Title] = "قضية {{case_number}} – {{court}}",
        [CaseTexts.TitleNoCourt] = "قضية {{case_number}}",
        [CaseTexts.FileTitle] = "ملف رقم {{file_number}} – {{court}}",
        [CaseTexts.FileTitleNoCourt] = "ملف رقم {{file_number}}",
        [CaseTexts.Session] = "جلسة يوم {{date}}:",
        [CaseTexts.Adjourned] = "اتأجلت لجلسة يوم {{next_date}} الساعة {{time}}.",
        [CaseTexts.AdjournedNoTime] = "اتأجلت لجلسة يوم {{next_date}}.",
        [CaseTexts.Reserved] = "اتحجزت للحكم، والحكم هيصدر يوم {{next_date}}.",
        [CaseTexts.Expert] = "اتحالت للخبير، وجلسة الخبير يوم {{next_date}}.",
        [CaseTexts.Reopened] = "المحكمة رجّعت القضية للمرافعة، والجلسة الجاية يوم {{next_date}}.",
        [CaseTexts.Transferred] = "المحكمة اتحكمت بعدم اختصاصها، والقضية اتحالت لمحكمة تانية. هنبلّغك بميعاد الجلسة الجديدة أول ما يتحدد.",
        [CaseTexts.Judgment] = "صدر الحكم في القضية.",
        [CaseTexts.StruckOff] = "القضية اتشطبت.",
        [CaseTexts.Stayed] = "المحكمة وقفت نظر الدعوى مؤقتاً.",
        [CaseTexts.OtherFallback] = "اتسجّل قرار في جلستك. للتفاصيل اكتب أكلم المحامي",
        [CaseTexts.Requirements] = "في الجلسة الجاية: {{requirements}}", // v2 (0094); v1 was «المطلوب: …»
        [CaseTexts.SuggestLawyer] = "لو حابب تعرف الخطوة الجاية وإيه الحلول المتاحة، اكتب «أكلم المحامي» وهنوصّلك بيه.",
        [CaseTexts.Awaiting] = "جلستك كانت يوم {{date}}، والقرار لسه ماتسجّلش. اسأل تاني بكرة، أو اكتب أكلم المحامي",
        [CaseTexts.NoSession] = "مفيش جلسة متسجلة للقضية دي لسه. لو حابب تعرف أكتر، اكتب «أكلم المحامي».",
        [CaseTexts.Next] = "الجلسة الجاية يوم {{date}} الساعة {{time}}.",
        [CaseTexts.NextNoTime] = "الجلسة الجاية يوم {{date}}.",
    };
}

/// <summary>The case question in a conversation (the booking tests' Hazem, with a fake Watheq).</summary>
public sealed partial class BookingFlowTests
{
    private CaseStatusDesk? _caseDesk;
    private FakeWatheq? _watheq;
    private FakeSimplifier? _simplifier;

    private const string Hidden = "EG.case1";

    private static readonly WatheqCase Adjourned = new("c1", "WTQ-2026-0001", "رقم 1520 لسنة 2026", "محكمة القاهرة الجديدة الابتدائية",
        new LastHearing("2026-12-09", "adjourned", null, true), null, new NextHearing("2027-01-10", "09:00", "تقديم أصل عقد البيع"));

    private static readonly WatheqCase Reserved = new("c2", "WTQ-2026-0003", null, null,
        new LastHearing("2026-12-09", "reserved_for_judgment", null, false), null, new NextHearing("2027-01-10", null, null));

    private static readonly WatheqCase Empty = new("c3", "WTQ-2026-0004", null, null, null, null, null);

    private void CaseStatusOn(params WatheqAnswer[] answers)
    {
        _watheq = new FakeWatheq(answers);
        _simplifier = new FakeSimplifier();
        _caseDesk = new CaseStatusDesk(_watheq, new MemorySessions(), _simplifier);
        _settings[CaseStatusDesk.SwitchKey] = "true";
        _settings[HazemResponder.RecipientsKey] = Number + "," + Hidden;
        foreach (var (k, v) in V121Texts.All)
        {
            _texts[k] = new ApprovedText(k, 1, v, k == CaseTexts.ListButton ? 20 : 600, true);
        }

        _texts[TextKeys.ExistingMatter] = new ApprovedText(TextKeys.ExistingMatter, 1, "رسالة حضرتك وصلت للمكتب، وهتتبلّغ للمسؤول عن موضوعك.", 300, true);
        _script["السلام عليكم"] = new("greeting", null, "unknown", null, 0.9);
        _script["قضيتي وصلت لإيه"] = new("existing_matter", null, "unknown", null, 0.9);
    }

    private static WatheqAnswer Found(params WatheqCase[] cases) => new WatheqAnswer.Cases("tok", 300, cases);

    [Fact]
    public async Task V121_his_case_after_the_4_digits_and_the_digits_never_reach_the_AI()
    {
        CaseStatusOn(Found(Adjourned));
        await Say("السلام عليكم");

        var asked = await Say("قضيتي وصلت لإيه");
        Assert.Equal([CaseTexts.AskLast4], Keys(asked));
        Assert.Empty(asked.Effects!.Tasks); // not the office: the question first

        var told = await Say("٢٣٧٥");
        Assert.Null(told.Effects!.Classification); // read by code
        Assert.Equal([CaseTexts.Reply], Keys(told));
        Assert.Equal(("201000000088", "2375", (string?)null), Assert.Single(_watheq!.Verified));
        var text = Assert.Single(told.Actions).Text!;
        Assert.StartsWith("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\nاتأجلت لجلسة يوم الأحد 10/1/2027 الساعة 9 الصبح.", text);
    }

    [Fact]
    public async Task V121_switched_off_B04_as_before()
    {
        CaseStatusOn(Found(Adjourned));
        _settings[CaseStatusDesk.SwitchKey] = "false";
        await Say("السلام عليكم");

        var d = await Say("قضيتي وصلت لإيه");
        Assert.DoesNotContain(CaseTexts.AskLast4, Keys(d));
        Assert.Empty(_watheq!.Verified);
    }

    [Fact]
    public async Task V121_a_wrong_answer_says_how_many_tries_are_left_then_the_lock()
    {
        CaseStatusOn(new WatheqAnswer.NoMatch(2), new WatheqAnswer.Locked(30));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var wrong = await Say("1111");
        Assert.Equal("البيانات دي مش مطابقة للي عند المكتب. فاضل محاولتين، اكتبها تاني.", Assert.Single(wrong.Actions).Text);
        var locked = await Say("2222");
        Assert.Equal("المحاولات خلصت. تقدر تحاول تاني بعد 30 دقيقة، أو اكتب «أكلم المحامي».", Assert.Single(locked.Actions).Text);

        _script["3333"] = new("other", null, "unknown", null, 0.9);
        var after = await Say("3333");
        Assert.Equal(2, _watheq!.Verified.Count); // locked: the question was let go, no third check
        Assert.NotNull(after.Effects!.Classification);
    }

    [Fact]
    public async Task V121_two_cases_are_told_together()
    {
        CaseStatusOn(Found(Adjourned, Reserved));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var text = Assert.Single((await Say("2375")).Actions).Text!;
        Assert.Contains("قضية رقم 1520 لسنة 2026", text);
        Assert.Contains("ملف رقم WTQ-2026-0003\nجلسة يوم الأربع 9/12/2026:\nاتحجزت للحكم، والحكم هيصدر يوم الأحد 10/1/2027.", text);
    }

    [Fact]
    public async Task V121_three_cases_or_more_he_picks_one()
    {
        CaseStatusOn(Found(Adjourned, Reserved, Empty));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var which = Assert.Single((await Say("2375")).Actions);
        Assert.Equal("تقصد أنهي قضية؟ اختار من القايمة أو اكتب رقمها:\n1. قضية رقم 1520 لسنة 2026\n2. ملف رقم WTQ-2026-0003\n3. ملف رقم WTQ-2026-0004", which.Text);
        Assert.Equal(["cs:1", "cs:2", "cs:3"], which.Interactive!.Choices.Select(c => c.Id));

        var picked = await Press("cs:3");
        Assert.Equal("ملف رقم WTQ-2026-0004\nمفيش جلسة متسجلة للقضية دي لسه. لو حابب تعرف أكتر، اكتب «أكلم المحامي».", Assert.Single(picked.Actions).Text);

        // v1.122: his case just told, his words about it are another message (the office), never the case again
        Assert.Contains(TextKeys.ExistingMatter, Keys(await Say("قضيتي وصلت لإيه")));
        Assert.Single(_watheq!.Verified);
        Assert.Equal(0, _watheq.CasesCalls);

        // the button still tells them again, within 5 minutes by the token (no digits asked again)
        ClientButtonOn();
        Assert.Equal([CaseTexts.Reply], Keys(await Press("sv:client")));
        Assert.Single(_watheq.Verified);
        Assert.Equal(1, _watheq.CasesCalls);
    }

    [Fact]
    public async Task V121_a_typed_number_picks_the_case_too()
    {
        CaseStatusOn(Found(Adjourned, Reserved, Empty));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        await Say("2375");

        Assert.StartsWith("قضية رقم 1520 لسنة 2026", Assert.Single((await Say("1")).Actions).Text);
    }

    [Fact]
    public async Task V121_a_hidden_number_is_asked_its_phone_the_first_time_only()
    {
        CaseStatusOn(Found(Adjourned), Found(Adjourned));
        await SayAs(Hidden, "السلام عليكم");

        Assert.Equal([CaseTexts.AskPhone], Keys(await SayAs(Hidden, "قضيتي وصلت لإيه")));
        Assert.Equal([CaseTexts.Reply], Keys(await SayAs(Hidden, "01000000000\n2375")));
        Assert.Equal((Hidden, "2375", (string?)"01000000000"), _watheq!.Verified[0]);

        _now = _now.AddHours(1); // the token ran out
        Assert.Equal([CaseTexts.AskLast4], Keys(await SayAs(Hidden, "قضيتي وصلت لإيه"))); // Watheq knows him now
    }

    [Fact]
    public async Task V121_words_with_no_digits_let_the_question_go()
    {
        CaseStatusOn(Found(Adjourned));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var d = await Say("مش فاكره");
        Assert.NotNull(d.Effects!.Classification); // read as any message
        Assert.Empty(_watheq!.Verified);
    }

    [Fact]
    public async Task V121_talk_to_the_lawyer_reaches_the_office_by_code()
    {
        CaseStatusOn(Found(Adjourned));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        await Say("2375");

        var d = await Say("أكلم المحامي");
        Assert.Null(d.Effects!.Classification);
        Assert.Contains(PendingTask.HumanRequested, d.Effects.Tasks.Select(t => t.Kind));
    }

    [Fact]
    public async Task V121_watheq_not_answering_and_the_office_has_his_message()
    {
        CaseStatusOn(new WatheqAnswer.Unavailable("unreachable"));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var d = await Say("2375");
        Assert.Equal([TextKeys.ExistingMatter], Keys(d));
        Assert.Equal(PendingTask.ExistingClientMessage, Assert.Single(d.Effects!.Tasks).Kind);
        Assert.Contains(d.Notes!, n => n.StartsWith("case status: watheq unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task V121_the_current_client_button_asks_the_digits_first()
    {
        CaseStatusOn(Found(Adjourned));
        ClientButtonOn();
        _settings[CaseStatusDesk.SwitchKey] = "true";
        await Say("السلام عليكم");

        var d = await Press("sv:client");
        Assert.Equal([CaseTexts.AskLast4], Keys(d));
        Assert.Empty(d.Effects!.Tasks);
    }

    [Fact]
    public async Task V121_an_other_decision_goes_to_the_AI_without_its_numbers()
    {
        var other = Adjourned with { LastHearing = new LastHearing("2026-12-09", "other", "إلزام المدعى عليه بسداد 15000 جنيه خلال 30 يوما", false) };
        CaseStatusOn(Found(other));
        _simplifier!.Line = "المحكمة طلبت إن الطرف التاني يدفع {رقم1} جنيه خلال {رقم2} يوم.";
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var text = Assert.Single((await Say("2375")).Actions).Text!;
        Assert.Equal("إلزام المدعى عليه بسداد {رقم1} جنيه خلال {رقم2} يوما", Assert.Single(_simplifier.Sent));
        Assert.Contains("المحكمة طلبت إن الطرف التاني يدفع 15000 جنيه خلال 30 يوم.", text);
    }

    [Fact]
    public async Task V121_an_other_line_that_lost_a_value_is_never_sent()
    {
        var other = Adjourned with { LastHearing = new LastHearing("2026-12-09", "other", "سداد 15000 جنيه", false) };
        CaseStatusOn(Found(other));
        _simplifier!.Line = "المحكمة طلبت دفع مبلغ 20000 جنيه.";
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var text = Assert.Single((await Say("2375")).Actions).Text!;
        Assert.DoesNotContain("20000", text);
        Assert.Contains("اتسجّل قرار في جلستك. للتفاصيل اكتب أكلم المحامي", text);
    }

    // ---------- the review of 2026-12-15 (the owner: «أيوه، صلحهم») ----------

    [Fact]
    public async Task V121_watheq_not_ready_his_digits_are_never_asked()
    {
        // Watheq not set (the server today), not answering, or refusing Hazem's key: B-04 at once, never a question for nothing
        CaseStatusOn(Found(Adjourned));
        _watheq!.Ready = false;
        await Say("السلام عليكم");

        var d = await Say("قضيتي وصلت لإيه");
        Assert.DoesNotContain(CaseTexts.AskLast4, Keys(d));
        Assert.NotEmpty(Keys(d));
        Assert.Equal(1, _watheq.ReadyCalls);
        Assert.Empty(_watheq.Verified);
    }

    [Fact]
    public async Task V121_the_current_client_button_goes_to_the_office_when_watheq_is_not_ready()
    {
        CaseStatusOn(Found(Adjourned));
        ClientButtonOn();
        _settings[CaseStatusDesk.SwitchKey] = "true";
        _watheq!.Ready = false;
        await Say("السلام عليكم");

        var d = await Press("sv:client");
        Assert.DoesNotContain(CaseTexts.AskLast4, Keys(d));
        Assert.Contains(PendingTask.ExistingClientMessage, d.Effects!.Tasks.Select(t => t.Kind)); // v1.116: the office at once
    }

    [Fact]
    public async Task V121_a_number_with_words_is_asked_again_never_checked()
    {
        // «عايز أدفع الـ 1500 الباقيين» is no answer: no Watheq try spent on it, and the AI never reads it while the question waits
        CaseStatusOn(Found(Adjourned));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var d = await Say("عايز أدفع الـ 1500 الباقيين");
        Assert.Equal([CaseTexts.AskLast4Again], Keys(d));
        Assert.Null(d.Effects!.Classification);
        Assert.Empty(_watheq!.Verified);

        Assert.Equal([CaseTexts.Reply], Keys(await Say("2375"))); // the digits alone, as asked
    }

    [Fact]
    public async Task V121_two_numbers_that_may_be_the_digits_are_asked_again()
    {
        CaseStatusOn(Found(Adjourned));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        Assert.Equal([CaseTexts.AskLast4Again], Keys(await Say("1990 2375")));
        Assert.Empty(_watheq!.Verified);
    }

    [Fact]
    public async Task V121_words_with_no_number_that_may_be_the_digits_let_the_question_go()
    {
        CaseStatusOn(Found(Adjourned));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var d = await Say("عايز أدفع 500 جنيه");
        Assert.NotNull(d.Effects!.Classification); // read as any message
        Assert.Empty(_watheq!.Verified);
    }

    [Fact]
    public async Task V121_the_digits_said_in_a_voice_note_are_read_by_code()
    {
        CaseStatusOn(Found(Adjourned));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var told = await Send(Voice("٢٣٧٥"));
        Assert.Null(told.Effects!.Classification); // never the AI
        Assert.Equal([CaseTexts.Reply], Keys(told));
        Assert.Equal("2375", Assert.Single(_watheq!.Verified).Last4);
    }

    [Fact]
    public async Task V121_a_voice_note_with_words_and_the_digits_is_asked_again_not_sent_to_the_AI()
    {
        CaseStatusOn(Found(Adjourned));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var d = await Send(Voice("آخر أربع أرقام ٢٣٧٥"));
        Assert.Null(d.Effects!.Classification);
        Assert.Equal([CaseTexts.AskLast4Again], Keys(d));
        Assert.Empty(_watheq!.Verified);
    }

    [Fact]
    public async Task V121_a_voice_note_not_heard_keeps_the_question()
    {
        CaseStatusOn(Found(Adjourned));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        await Send(Voice(null));
        var told = await Say("2375");
        Assert.Null(told.Effects!.Classification);
        Assert.Equal([CaseTexts.Reply], Keys(told));
    }

    [Fact]
    public async Task V121_the_case_is_picked_by_its_own_number()
    {
        CaseStatusOn(Found(Adjourned, Reserved, Empty));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        await Say("2375");

        Assert.StartsWith("قضية رقم 1520 لسنة 2026", Assert.Single((await Say("1520")).Actions).Text);
    }

    [Fact]
    public async Task V121_no_case_picked_after_asking_again_the_office_has_his_message()
    {
        CaseStatusOn(Found(Adjourned, Reserved, Empty));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        await Say("2375");

        Assert.Equal([CaseTexts.Which], Keys(await Say("9999")));
        Assert.Equal([CaseTexts.Which], Keys(await Say("8888")));
        var d = await Say("7777");
        Assert.Equal([TextKeys.ExistingMatter], Keys(d)); // never «مقدرتش أتأكد من البيانات»: he proved who he is
        Assert.Equal(PendingTask.ExistingClientMessage, Assert.Single(d.Effects!.Tasks).Kind);
    }

    [Fact]
    public async Task V121_words_naming_none_of_his_cases_let_the_pick_go()
    {
        CaseStatusOn(Found(Adjourned, Reserved, Empty));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        await Say("2375");

        Assert.NotNull((await Say("عايز أدفع الـ 1500 الباقيين")).Effects!.Classification); // another message
    }

    private IncomingMessage Voice(string? heard) => new($"wamid.{++_turn}", MessageType.Audio, null, null, null,
        Media: new MediaRef(MediaStatus.Stored, "office-media", "voice.ogg", "audio/ogg", 1000, Voice: true),
        Transcript: heard is null ? new Transcript(Transcript.Failed, null, null) : new Transcript(Transcript.Done, heard, "ar"));

    private Task<TurnDecision> SayAs(string waId, string text) =>
        Send(new Turn($"wt:{++_turn}", waId, null, [new IncomingMessage($"wamid.{++_turn}", MessageType.Text, text, null, null)]));

    private sealed class FakeWatheq(params WatheqAnswer[] answers) : IWatheqClient
    {
        private readonly Queue<WatheqAnswer> _answers = new(answers);

        public List<(string WaId, string Last4, string? Phone)> Verified { get; } = [];

        public int CasesCalls { get; private set; }

        public bool Ready { get; set; } = true;

        public int ReadyCalls { get; private set; }

        public Task<bool> ReadyAsync(CancellationToken ct)
        {
            ReadyCalls++;
            return Task.FromResult(Ready);
        }

        public Task<WatheqAnswer> VerifyAsync(string waId, string last4, string? phone, CancellationToken ct)
        {
            Verified.Add((waId, last4, phone));
            return Task.FromResult(_answers.Count > 0 ? _answers.Dequeue() : new WatheqAnswer.Unavailable("no answer scripted"));
        }

        public Task<WatheqAnswer> CasesAsync(string token, CancellationToken ct)
        {
            CasesCalls++;
            return Task.FromResult<WatheqAnswer>(new WatheqAnswer.Cases(null, 0, [Adjourned]));
        }
    }

    private sealed class FakeSimplifier : IDecisionSimplifier
    {
        public string? Line { get; set; }

        public List<string> Sent { get; } = [];

        public Task<SimplifyOutcome> SimplifyAsync(string maskedText, HazemSettings settings, CancellationToken ct)
        {
            Sent.Add(maskedText);
            return Task.FromResult(new SimplifyOutcome(Line, Line is null ? "no_key" : null));
        }
    }

    private sealed class MemorySessions : ICaseSessionStore
    {
        private readonly Dictionary<string, CaseSession> _rows = [];

        public Task<CaseSession?> LoadAsync(string waId, CancellationToken ct) =>
            Task.FromResult(_rows.TryGetValue(waId, out var s) ? s : null);

        public Task SaveAsync(CaseSession session, CancellationToken ct)
        {
            _rows[session.WaId] = session;
            return Task.CompletedTask;
        }
    }
}
