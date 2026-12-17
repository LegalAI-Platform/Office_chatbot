using Office.Application.CaseStatus;
using Office.Application.Texts;

namespace Office.UnitTests;

/// <summary>
/// DECISIONS v1.122 (B-04.1). The owner (2026-12-16): «حصل ايه في جلسة 12/12؟», «موافق اشتغل علي اللي اتفقنا عليه», «اعمل الصح».
/// His case just told, he names one hearing (by its date, «اللي قبلها», «أول جلسة») or asks for them all. Hazem answers from
/// Watheq's «hearings». A hearing it cannot find exactly goes to the office.
/// </summary>
internal static class V122HearingTexts
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        [HearingTexts.One] = "جلسة يوم {{date}}: {{decision}}",
        [HearingTexts.ListTitle] = "الجلسات اللي فاتت:",
        [HearingTexts.ListLine] = "• {{date}}: {{decision}}",
        [HearingTexts.ListMore] = "(دي آخر الجلسات بس، فيه أقدم منهم)",
        [HearingTexts.ListFooter] = "لو عايز تعرف تفاصيل جلسة منهم، اكتب تاريخها.",
        [HearingTexts.Adjourned] = "اتأجلت",
        [HearingTexts.Reserved] = "اتحجزت للحكم",
        [HearingTexts.Expert] = "اتحالت للخبير",
        [HearingTexts.Reopened] = "رجعت للمرافعة",
        [HearingTexts.Transferred] = "اتحالت لمحكمة تانية",
        [HearingTexts.Judgment] = "صدر الحكم",
        [HearingTexts.StruckOff] = "اتشطبت",
        [HearingTexts.Stayed] = "اتوقفت",
        [HearingTexts.Other] = "اتسجّل فيها قرار",
    };
}

public sealed class CaseHearingsTests
{
    internal static readonly WatheqCase Five = new("c1", "WTQ-2026-0001", "رقم 1520 لسنة 2026", "محكمة القاهرة الجديدة الابتدائية",
        new LastHearing("2026-12-16", "adjourned", "علشان الخصم يقدّم مذكرة", false), null, new NextHearing("2027-01-10", "09:00", null),
        [
            new HeldHearing("2026-12-16", "adjourned", "علشان الخصم يقدّم مذكرة"),
            new HeldHearing("2026-10-01", "adjourned", "لإعلان المدعى عليه"),
            new HeldHearing("2026-11-01", "referred_to_expert", null),
            new HeldHearing("2026-12-12", "reopened_for_pleading", "رجعت للمرافعة بعد تقرير الخبير"),
            new HeldHearing("2026-11-20", "other", "ضم الدعوى للدعوى رقم 450 لسنة 2026"),
        ]);

    private static IReadOnlyDictionary<string, ApprovedText> Texts() =>
        V121Texts.All.Concat(V122HearingTexts.All).ToDictionary(kv => kv.Key, kv => new ApprovedText(kv.Key, 1, kv.Value, 600, true));

    [Theory]
    [InlineData("حصل ايه في جلسة 12/12؟", "2026-12-12")]
    [InlineData("جلسة ١٢/١٢ كان فيها ايه", "2026-12-12")]
    [InlineData("جلسة 1-10-2026", "2026-10-01")]
    [InlineData("جلسة 2026-11-20", "2026-11-20")]
    [InlineData("جلسة 20/11/26", "2026-11-20")]
    public void A_date_in_his_words_names_its_hearing(string words, string date) =>
        Assert.Equal(date, CaseHearings.Find([Five], words, null, null, null)!.Hearing.Date);

    [Theory]
    [InlineData("حصل ايه في جلسة 5/12؟")]       // no hearing that day
    [InlineData("جلسة 12/12/2025")]              // the year says another
    [InlineData("حصل ايه في الجلسة اللي قبلها")] // no date, no count
    public void A_hearing_not_found_exactly_is_none(string words) =>
        Assert.Null(CaseHearings.Find([Five], words, null, null, null));

    [Fact]
    public void Two_cases_with_a_hearing_that_day_are_none() =>
        Assert.Null(CaseHearings.Find([Five, Five with { CaseId = "c2" }], "جلسة 12/12", null, null, null));

    [Fact]
    public void The_count_from_the_first_and_back_from_the_one_told_last()
    {
        Assert.Equal("2026-10-01", CaseHearings.Find([Five], "اول جلسة", null, 1, null)!.Hearing.Date);
        Assert.Equal("2026-11-01", CaseHearings.Find([Five], "التانية", null, 2, null)!.Hearing.Date);
        Assert.Equal("2026-12-12", CaseHearings.Find([Five], "اللي قبلها", 1, null, null)!.Hearing.Date);       // before the last
        Assert.Equal("2026-11-01", CaseHearings.Find([Five], "اللي قبلها", 1, null, "2026-11-20")!.Hearing.Date); // before the one told
        Assert.Null(CaseHearings.Find([Five], "اللي قبلها", 1, null, "2026-10-01"));                               // none before the first
        Assert.Null(CaseHearings.Find([Five], "الجلسة العاشرة", null, 10, null));
        Assert.True(CaseHearings.Find([Five], "جلسة 16/12", null, null, null)!.IsLast);
    }

    [Fact]
    public void A_past_hearing_says_its_decision_in_a_few_words_and_the_office_s_text()
    {
        var found = CaseHearings.Find([Five], "جلسة 12/12", null, null, null)!;
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم السبت 12/12/2026: رجعت للمرافعة\n" +
                     "رجعت للمرافعة بعد تقرير الخبير", CaseHearings.RenderOne(found, Texts()));
    }

    [Fact]
    public void A_past_judgment_says_the_office_s_text_then_the_lawyer()
    {
        var judged = Five with { Hearings = [new HeldHearing("2026-11-01", "judgment", "برفض الدعوى"), new HeldHearing("2026-12-16", "adjourned", null)] };
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأحد 1/11/2026: صدر الحكم\nبرفض الدعوى\n" +
                     V121Texts.All[CaseTexts.SuggestLawyer],
            CaseHearings.RenderOne(CaseHearings.Find([judged], "جلسة 1/11", null, null, null)!, Texts()));
    }

    [Fact]
    public void The_list_is_one_line_a_hearing_oldest_first_and_says_when_it_is_cut() =>
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nالجلسات اللي فاتت:\n" +
                     "• الخميس 1/10/2026: اتأجلت\n• الأحد 1/11/2026: اتحالت للخبير\n• الجمعة 20/11/2026: اتسجّل فيها قرار\n" +
                     "• السبت 12/12/2026: رجعت للمرافعة\n• الأربع 16/12/2026: اتأجلت\n(دي آخر الجلسات بس، فيه أقدم منهم)",
            CaseHearings.RenderList(Five with { HearingsTotal = 42 }, Texts()));

    [Fact]
    public void No_hearings_from_watheq_no_list() =>
        Assert.Null(CaseHearings.RenderList(Five with { Hearings = null }, Texts()));
}

public sealed partial class BookingFlowTests
{
    private void HearingsOn()
    {
        TestersOnly(Number, Found(CaseHearingsTests.Five));
        foreach (var (k, v) in V122HearingTexts.All)
        {
            _texts[k] = new ApprovedText(k, 1, v, 600, true);
        }
    }

    private void AsksHearing(string words, string field, int? back = null, int? order = null, IReadOnlyList<HearingPick>? picks = null) =>
        _script[words] = new("existing_matter", null, "unknown", null, 0.9, CaseField: field,
            HearingPicks: picks ?? (back is null && order is null ? null : [new HearingPick(order, null, back)]));

    private async Task Told()
    {
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        Assert.Equal([CaseTexts.Reply], Keys(await Say("1234")));
    }

    [Fact]
    public async Task V122_after_his_case_a_hearing_he_names_by_its_date_then_the_one_before_it()
    {
        HearingsOn();
        await Told();
        AsksHearing("حصل ايه في جلسة 12/12؟", "one_hearing");
        Assert.Contains("جلسة يوم السبت 12/12/2026: رجعت للمرافعة", Assert.Single((await Say("حصل ايه في جلسة 12/12؟")).Actions).Text);
        AsksHearing("والجلسة اللي قبلها؟", "one_hearing", back: 1);
        Assert.Contains("جلسة يوم الجمعة 20/11/2026: اتسجّل فيها قرار\nضم الدعوى للدعوى رقم 450 لسنة 2026",
            Assert.Single((await Say("والجلسة اللي قبلها؟")).Actions).Text);
    }

    [Fact]
    public async Task V122_the_same_hearing_again_or_a_day_with_no_hearing_goes_to_the_office()
    {
        HearingsOn();
        await Told();
        AsksHearing("حصل ايه في جلسة 12/12؟", "one_hearing");
        await Say("حصل ايه في جلسة 12/12؟");
        AsksHearing("طب جلسة 12/12 تاني", "one_hearing");
        Assert.DoesNotContain(CaseTexts.Reply, Keys(await Say("طب جلسة 12/12 تاني")));
        AsksHearing("وجلسة 5/12؟", "one_hearing");
        Assert.DoesNotContain(CaseTexts.Reply, Keys(await Say("وجلسة 5/12؟")));
    }

    [Fact]
    public async Task V122_every_hearing_once_with_the_footer()
    {
        HearingsOn();
        await Told();
        AsksHearing("عايز اعرف كل الجلسات", "all_hearings");
        var said = Assert.Single((await Say("عايز اعرف كل الجلسات")).Actions).Text!;
        Assert.Contains("الجلسات اللي فاتت:\n• الخميس 1/10/2026: اتأجلت", said);
        Assert.EndsWith("لو عايز تعرف تفاصيل جلسة منهم، اكتب تاريخها.", said);
        AsksHearing("ابعتلي الجلسات تاني", "all_hearings");
        Assert.DoesNotContain(CaseTexts.Reply, Keys(await Say("ابعتلي الجلسات تاني")));
    }

    [Fact]
    public async Task V122_without_the_hearing_texts_a_hearing_question_goes_to_the_office()
    {
        TestersOnly(Number, Found(CaseHearingsTests.Five));
        await Told();
        AsksHearing("حصل ايه في جلسة 12/12؟", "one_hearing");
        Assert.DoesNotContain(CaseTexts.Reply, Keys(await Say("حصل ايه في جلسة 12/12؟")));
    }
}

/// <summary>
/// DECISIONS v1.122. The owner's test (2026-12-17): «قضيتي بتاعت يوم 16/11 حصل فيها ايه» got the question for his digits, then his
/// case in general. «Yes, fix it»: what he asked first is answered once he is proved; if it cannot be, his case in general.
/// </summary>
public sealed partial class BookingFlowTests
{
    private async Task<string> AskedFirstThenProved(string words)
    {
        await Say("السلام عليكم");
        Assert.Equal([CaseTexts.AskLast4], Keys(await Say(words)));
        var d = await Say("1234");
        Assert.Equal([CaseTexts.Reply], Keys(d));
        return Assert.Single(d.Actions).Text!;
    }

    [Fact]
    public async Task V122_a_hearing_asked_first_is_the_answer_once_he_is_proved()
    {
        HearingsOn();
        AsksHearing("قضيتي بتاعت يوم 12/12 حصل فيها ايه", "one_hearing");
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم السبت 12/12/2026: رجعت للمرافعة\n" +
                     "رجعت للمرافعة بعد تقرير الخبير", await AskedFirstThenProved("قضيتي بتاعت يوم 12/12 حصل فيها ايه"));
        AsksHearing("واللي قبلها؟", "one_hearing", back: 1); // he goes on from it
        Assert.Contains("جلسة يوم الجمعة 20/11/2026", Assert.Single((await Say("واللي قبلها؟")).Actions).Text);
    }

    [Fact]
    public async Task V122_an_item_asked_first_is_the_answer_once_he_is_proved()
    {
        HearingsOn();
        AsksHearing("الجلسة الجاية امتى", "next_hearing");
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nالجلسة الجاية يوم الأحد 10/1/2027 الساعة 9 الصبح.",
            await AskedFirstThenProved("الجلسة الجاية امتى"));
    }

    [Fact]
    public async Task V122_a_hearing_asked_first_and_not_found_his_case_in_general()
    {
        HearingsOn();
        AsksHearing("حصل ايه في جلسة 5/12", "one_hearing");
        Assert.Contains("جلسة يوم الأربع 16/12/2026:", await AskedFirstThenProved("حصل ايه في جلسة 5/12"));
    }

    [Fact]
    public async Task V122_asked_in_general_his_case_in_general_as_before()
    {
        HearingsOn();
        Assert.Contains("جلسة يوم الأربع 16/12/2026:", await AskedFirstThenProved("قضيتي وصلت لإيه"));
    }
}

/// <summary>
/// DECISIONS v1.122. The owner's test (2026-12-17): «هات اول جلسه خالص في القضيه بعدها اخر جلسه» went to the office: one hearing a
/// message only. «نفذ اللي اتفقنا عليه»: each hearing he names (up to 3), each with its own lines; the list of them all, the last 10.
/// </summary>
public sealed class SeveralHearingsTests
{
    private static IReadOnlyDictionary<string, ApprovedText> Texts() =>
        V121Texts.All.Concat(V122HearingTexts.All).ToDictionary(kv => kv.Key, kv => new ApprovedText(kv.Key, 1, kv.Value, 600, true));

    [Fact]
    public void The_first_and_the_last_in_his_order() =>
        Assert.Equal(["2026-10-01", "2026-12-16"], CaseHearings.FindAll([CaseHearingsTests.Five], "اول جلسة وبعدها اخر جلسة",
            [new HearingPick(1, null, null), new HearingPick(null, 1, null)], null).Select(f => f.Hearing.Date));

    [Fact]
    public void Two_dates_each_once_and_a_date_with_no_hearing_left_out() =>
        Assert.Equal(["2026-12-12", "2026-11-01"], CaseHearings.FindAll([CaseHearingsTests.Five],
            "جلسة 12/12 وجلسة 1/11 وجلسة 5/12 و12/12 تاني", null, null).Select(f => f.Hearing.Date));

    [Fact]
    public void From_the_end_and_out_of_range() =>
        Assert.Equal(["2026-12-12"], CaseHearings.FindAll([CaseHearingsTests.Five], "اللي قبل الاخيرة",
            [new HearingPick(null, 2, null), new HearingPick(9, null, null)], null).Select(f => f.Hearing.Date));

    [Fact]
    public void Two_hearings_one_title_a_blank_line_between()
    {
        var found = CaseHearings.FindAll([CaseHearingsTests.Five], "جلسة 1/10 و12/12", null, null);
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الخميس 1/10/2026: اتأجلت\nلإعلان المدعى عليه\n\n" +
                     "جلسة يوم السبت 12/12/2026: رجعت للمرافعة\nرجعت للمرافعة بعد تقرير الخبير", CaseHearings.RenderMany(found, Texts()));
    }

    [Fact]
    public void Thirty_hearings_the_list_holds_the_last_ten_and_says_there_are_older()
    {
        var thirty = Enumerable.Range(0, 30).Select(i => new HeldHearing(new DateOnly(2025, 1, 1).AddDays(7 * i).ToString("yyyy-MM-dd"), "adjourned", null)).ToList();
        var list = CaseHearings.RenderList(CaseHearingsTests.Five with { Hearings = thirty, HearingsTotal = 30 }, Texts())!;
        Assert.Equal(10, list.Split('\n').Count(l => l.StartsWith('•')));
        Assert.EndsWith("(دي آخر الجلسات بس، فيه أقدم منهم)", list);
        Assert.DoesNotContain("1/1/2025", list);
    }

    [Fact]
    public void Five_hearings_all_in_the_list_and_no_older_line() =>
        Assert.DoesNotContain("أقدم", CaseHearings.RenderList(CaseHearingsTests.Five with { HearingsTotal = 5 }, Texts()));
}

public sealed partial class BookingFlowTests
{
    [Fact]
    public async Task V122_the_first_and_the_last_hearing_in_one_message()
    {
        HearingsOn();
        await Told();
        AsksHearing("هات اول جلسه خالص بعدها اخر جلسه", "one_hearing", picks: [new HearingPick(1, null, null), new HearingPick(null, 1, null)]);
        var d = await Say("هات اول جلسه خالص بعدها اخر جلسه");
        Assert.Equal([CaseTexts.Reply], Keys(d));
        var said = Assert.Single(d.Actions).Text!;
        Assert.StartsWith("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الخميس 1/10/2026: اتأجلت", said);
        Assert.Contains("\n\nجلسة يوم الأربع 16/12/2026: اتأجلت", said);
        AsksHearing("واللي قبلها؟", "one_hearing", back: 1); // from the last one told
        Assert.Contains("جلسة يوم السبت 12/12/2026", Assert.Single((await Say("واللي قبلها؟")).Actions).Text);
    }

    [Fact]
    public async Task V122_four_hearings_named_three_told_and_the_footer()
    {
        HearingsOn();
        await Told();
        AsksHearing("جلسة 1/10 و1/11 و20/11 و12/12", "one_hearing");
        var said = Assert.Single((await Say("جلسة 1/10 و1/11 و20/11 و12/12")).Actions).Text!;
        Assert.Equal(3, said.Split('\n').Count(l => l.StartsWith("جلسة يوم")));
        Assert.DoesNotContain("12/12/2026", said);
        Assert.EndsWith("لو عايز تعرف تفاصيل جلسة منهم، اكتب تاريخها.", said);
    }
}
