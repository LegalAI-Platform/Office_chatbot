using Office.Application.CaseStatus;
using Office.Application.Responders;
using Office.Application.Texts;

namespace Office.UnitTests;

/// <summary>
/// DECISIONS v1.122 (B-04.1). The owner (2026-12-16): «نص القرار يروح للاي اي ويعمل بقى الاي اي رساله كويسه… بزرار».
/// With hazem.case_status_writer on, each case of the full answer is written by the AI from its facts, every value a
/// placeholder, and the code checks it. Anything wrong falls back to the approved texts. Off: exactly as before.
/// </summary>
public sealed class CaseFactsTests
{
    private static readonly WatheqCase Adjourned = new("c1", "WTQ-2026-0001", "رقم 1520 لسنة 2026", "محكمة القاهرة الجديدة الابتدائية",
        new LastHearing("2026-12-09", "adjourned", "التأجيل لإعلان الخصم", true), null, new NextHearing("2027-01-10", "09:00", "تقديم أصل عقد البيع"));

    private static readonly WatheqCase Joined = new("c2", "WTQ-2026-0002", "رقم 2741 لسنة 2026", null,
        new LastHearing("2026-12-14", "other", "ضم الدعوى للدعوى رقم 450 لسنة 2026 للارتباط", false), null,
        new NextHearing("2027-01-20", null, "إيصالات الأجرة عن 3 شهور"));

    [Fact]
    public void The_facts_hold_every_value_as_a_placeholder()
    {
        var f = CaseFacts.Build(Adjourned)!;
        Assert.Equal("القضية: {القضية}\nالمحكمة: {المحكمة}\nآخر جلسة: {الجلسة}\nنوع القرار: تأجيل\nنص القرار: التأجيل لإعلان الخصم\n" +
                     "الجلسة الجاية: {الجاية}\nساعة الجلسة الجاية: {الساعة}\nالمطلوب منه للجلسة الجاية: تقديم أصل عقد البيع", f.Text);
        Assert.Equal("قضية رقم 1520 لسنة 2026", f.Values["{القضية}"]);
        Assert.Equal("الأربع 9/12/2026", f.Values["{الجلسة}"]);
        Assert.Equal("الأحد 10/1/2027", f.Values["{الجاية}"]);
        Assert.Equal("9 الصبح", f.Values["{الساعة}"]);
        Assert.DoesNotContain(f.Text, char.IsDigit);
    }

    [Fact]
    public void Numbers_in_the_decision_and_the_requirements_are_placeholders_numbered_once()
    {
        var f = CaseFacts.Build(Joined)!;
        Assert.Contains("نص القرار: ضم الدعوى للدعوى رقم {رقم1} لسنة {رقم2} للارتباط", f.Text);
        Assert.Contains("المطلوب منه للجلسة الجاية: إيصالات الأجرة عن {رقم3} شهور", f.Text);
        Assert.DoesNotContain("المحكمة:", f.Text); // no court from Watheq
        Assert.Equal(("450", "2026", "3"), (f.Values["{رقم1}"], f.Values["{رقم2}"], f.Values["{رقم3}"]));
        Assert.DoesNotContain(System.Text.RegularExpressions.Regex.Replace(f.Text, @"\{[^{}]+\}", ""), char.IsDigit); // only inside placeholders
    }

    [Fact]
    public void Nothing_to_write_without_a_hearing_held_or_with_its_decision_not_recorded()
    {
        Assert.Null(CaseFacts.Build(new WatheqCase("c3", "WTQ-2026-0004", null, null, null, null, null)));
        Assert.Null(CaseFacts.Build(Adjourned with { AwaitingDecision = new AwaitingDecision("2026-12-09") }));
        Assert.Null(CaseFacts.Build(Adjourned with { LastHearing = Adjourned.LastHearing! with { Decision = "something_new" } }));
    }

    private const string Good = "{القضية} – {المحكمة}\nفي جلسة يوم {الجلسة} المحكمة أجلت القضية علشان الخصم يتبلّغ.\n" +
                                "الجلسة الجاية يوم {الجاية} الساعة {الساعة}، ومطلوب منك تقديم أصل عقد البيع.";

    [Fact]
    public void A_message_that_keeps_the_rules_gets_its_values_back()
    {
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nفي جلسة يوم الأربع 9/12/2026 المحكمة أجلت القضية علشان الخصم يتبلّغ.\n" +
                     "الجلسة الجاية يوم الأحد 10/1/2027 الساعة 9 الصبح، ومطلوب منك تقديم أصل عقد البيع.",
            CaseFacts.Restore(Good, CaseFacts.Build(Adjourned)!));
    }

    [Theory]
    [InlineData("{القضية} – {المحكمة}\nالمحكمة أجلت القضية لجلسة {الجاية} {الساعة}.")]         // the last hearing left out
    [InlineData(Good + "\nوالحكم غالبًا بعد 3 شهور.")]                                              // a digit of its own
    [InlineData(Good + " {تاريخ1}")]                                                                  // a placeholder not in the facts
    [InlineData(Good + " [ملاحظة]")]
    [InlineData(Good + " https://example.com")]
    [InlineData("")]
    [InlineData(null)]
    public void A_message_that_breaks_a_rule_is_not_taken(string? message) =>
        Assert.Null(CaseFacts.Restore(message, CaseFacts.Build(Adjourned)!));

    [Fact]
    public void A_message_too_long_is_not_taken() =>
        Assert.Null(CaseFacts.Restore(Good + "\n" + new string('ا', CaseFacts.MaxChars), CaseFacts.Build(Adjourned)!));
}

public sealed partial class BookingFlowTests
{
    private FakeCaseWriter? _caseWriter;

    private void WriterOn(string? message, params WatheqAnswer[] answers)
    {
        TestersOnly(Number, answers);
        _caseWriter = new FakeCaseWriter { Message = message };
        _caseDesk = new CaseStatusDesk(_watheq!, new MemorySessions(), null, _caseWriter);
        _settings[CaseStatusDesk.WriterKey] = "true";
    }

    private static readonly WatheqCase Written = new("c1", "WTQ-2026-0001", "رقم 1520 لسنة 2026", "محكمة القاهرة الجديدة الابتدائية",
        new LastHearing("2026-12-09", "adjourned", null, true), null, new NextHearing("2027-01-10", "09:00", "تقديم أصل عقد البيع"));

    private async Task<string> CaseText()
    {
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        var d = await Say("1234");
        Assert.Equal([CaseTexts.Reply], Keys(d));
        return Assert.Single(d.Actions).Text!;
    }

    [Fact]
    public async Task V122_the_writer_on_his_case_in_the_ais_words_with_the_values_back_and_the_lawyers_line()
    {
        WriterOn("{القضية} – {المحكمة}\nفي جلسة يوم {الجلسة} المحكمة أجلت القضية.\nالجلسة الجاية يوم {الجاية} الساعة {الساعة}، ومطلوب منك تقديم أصل عقد البيع.",
            Found(Written));
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nفي جلسة يوم الأربع 9/12/2026 المحكمة أجلت القضية.\n" +
                     "الجلسة الجاية يوم الأحد 10/1/2027 الساعة 9 الصبح، ومطلوب منك تقديم أصل عقد البيع.\n" + V121Texts.All[CaseTexts.SuggestLawyer],
            await CaseText());
        Assert.DoesNotContain(Assert.Single(_caseWriter!.Sent), char.IsDigit); // no value ever sent to the AI
    }

    [Fact]
    public async Task V122_the_writer_breaking_a_rule_his_case_goes_in_the_approved_texts()
    {
        WriterOn("{القضية}\nالجلسة الجاية بعد 3 أسابيع.", Found(Written));
        Assert.StartsWith("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:", await CaseText());
    }

    [Fact]
    public async Task V122_the_writer_down_his_case_goes_in_the_approved_texts()
    {
        WriterOn(null, Found(Written));
        Assert.StartsWith("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:", await CaseText());
    }

    [Fact]
    public async Task V122_the_writer_off_never_asked_exactly_as_before()
    {
        WriterOn("{القضية} – {المحكمة}", Found(Written));
        _settings[CaseStatusDesk.WriterKey] = "false";
        Assert.StartsWith("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:", await CaseText());
        Assert.Empty(_caseWriter!.Sent);
    }

    [Fact]
    public async Task V122_with_the_writer_on_an_item_asked_alone_is_still_its_approved_lines()
    {
        WriterOn("{القضية} – {المحكمة}\nفي جلسة يوم {الجلسة} المحكمة أجلت القضية.\nالجلسة الجاية يوم {الجاية} الساعة {الساعة}.", Found(Written));
        await CaseText();
        Asks("الجلسة الجاية امتى", "next_hearing");
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nالجلسة الجاية يوم الأحد 10/1/2027 الساعة 9 الصبح.",
            Assert.Single((await Say("الجلسة الجاية امتى")).Actions).Text);
        Assert.Single(_caseWriter!.Sent); // the whole case only
    }

    private sealed class FakeCaseWriter : ICaseWriter
    {
        public string? Message { get; set; }

        public List<string> Sent { get; } = [];

        public Task<CaseWriteOutcome> WriteAsync(string facts, HazemSettings settings, CancellationToken ct)
        {
            Sent.Add(facts);
            return Task.FromResult(new CaseWriteOutcome(Message, Message is null ? "no_key" : null));
        }
    }
}

/// <summary>
/// DECISIONS v1.122. The owner (2026-12-16): «انا حاسس يقول نص الحكم عادي», then «موافق». A judgment says what the office wrote for
/// the client in «نص القرار» after «صدر الحكم»; left empty (the lawyer tells him first), «صدر الحكم» alone. «اكتب أكلم المحامي» after
/// every judgment. Who won never leaves Watheq.
/// </summary>
public sealed class JudgmentTextTests
{
    private const string Lawyer = "لو حابب تعرف الخطوة الجاية وإيه الحلول المتاحة، اكتب «أكلم المحامي» وهنوصّلك بيه.";

    private static WatheqCase Judged(string? text, bool suggest = false) => new("c1", "WTQ-2026-0001", "رقم 1520 لسنة 2026",
        "محكمة القاهرة الجديدة الابتدائية", new LastHearing("2026-12-09", "judgment", text, suggest), null, null);

    private static IReadOnlyDictionary<string, ApprovedText> Texts() =>
        V121Texts.All.ToDictionary(kv => kv.Key, kv => new ApprovedText(kv.Key, 1, kv.Value, 600, true));

    [Fact]
    public void A_judgment_with_the_office_s_text_says_it_and_the_lawyer_line() =>
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\nصدر الحكم في القضية.\n" +
                     "المحكمة حكمت بإلزام المدعى عليه بدفع 50000 جنيه.\n" + Lawyer,
            CaseReply.Render(Judged("المحكمة حكمت بإلزام المدعى عليه بدفع 50000 جنيه."), Texts(), null));

    [Fact]
    public void A_judgment_left_empty_says_only_that_it_was_given_and_the_lawyer_line() =>
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\nصدر الحكم في القضية.\n" + Lawyer,
            CaseReply.Render(Judged(null), Texts(), null));

    [Fact]
    public void Asked_alone_the_last_decision_of_a_judgment_is_the_same() =>
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\nصدر الحكم في القضية.\nبرفض الدعوى.\n" + Lawyer,
            CaseReply.Render(Judged("برفض الدعوى."), Texts(), null, CaseField.LastDecision));

    [Fact]
    public void The_writer_takes_a_judgment_only_with_the_office_s_text()
    {
        Assert.Null(CaseFacts.Build(Judged(null)));
        Assert.Contains("نوع القرار: صدور حكم", CaseFacts.Build(Judged("برفض الدعوى"))!.Text);
        Assert.Contains("نص القرار: برفض الدعوى", CaseFacts.Build(Judged("برفض الدعوى"))!.Text);
    }
}
