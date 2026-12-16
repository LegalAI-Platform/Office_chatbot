using Office.Application.CaseStatus;
using Office.Application.Conversations;
using Office.Application.Responders;
using Office.Application.Texts;
using Office.Application.Turns;

namespace Office.UnitTests;

/// <summary>
/// DECISIONS v1.122 (B-04.1): the case question for the testers only (hazem.case_status_testers, the switch off), and the next
/// hearing said after a «أخرى» decision unless its line says that day already.
/// </summary>
public sealed class CaseStatusV122RulesTests
{
    private static Dictionary<string, ApprovedText> Texts() => V121Texts.All.ToDictionary(kv => kv.Key, kv => new ApprovedText(kv.Key, 1, kv.Value, 300, true));

    private static WatheqCase Other(string? next, string? time = "09:00", string? requirements = null) =>
        new("c1", "WTQ-2026-0001", "رقم 1520 لسنة 2026", "محكمة القاهرة الجديدة الابتدائية",
            new LastHearing("2026-12-09", "other", "قررت المحكمة ضم الدعوى رقم 450 لسنة 2026 وحددت جلسة 20/1/2027 لنظرهما معا", false),
            null, next is null ? null : new NextHearing(next, time, requirements));

    private static Turn From(string waId, string? username = null) =>
        new("wt:1", waId, null, [new IncomingMessage("wamid.1", MessageType.Text, "قضيتي وصلت لإيه", null, null)], username);

    private static HazemSettings Settings(string? testers, bool on = false) => new(new Dictionary<string, string>
    {
        [CaseStatusDesk.SwitchKey] = on ? "true" : "false",
        [CaseStatusDesk.TestersKey] = testers ?? "",
    });

    [Fact]
    public void A_tester_has_the_case_question_with_the_switch_off()
    {
        var texts = Texts();
        Assert.True(CaseStatusDesk.OnFor(Settings("201000000099, 201000000088"), texts, From("201000000088")));
        Assert.True(CaseStatusDesk.OnFor(Settings("@ahmed.case"), texts, From("EG.hidden1", "Ahmed.Case"))); // a username, any case
        Assert.False(CaseStatusDesk.OnFor(Settings("201000000099"), texts, From("201000000088")));
        Assert.False(CaseStatusDesk.On(Settings("201000000088"), texts)); // the switch itself stays off
    }

    [Fact]
    public void An_empty_list_changes_nothing()
    {
        var texts = Texts();
        Assert.False(CaseStatusDesk.OnFor(Settings(""), texts, From("201000000088")));
        Assert.False(CaseStatusDesk.OnFor(new HazemSettings(new Dictionary<string, string>()), texts, From("201000000088")));
        Assert.True(CaseStatusDesk.OnFor(Settings("", on: true), texts, From("201000000088"))); // on: everyone, as v1.121
    }

    [Fact]
    public void A_text_turned_off_is_off_for_the_testers_too()
    {
        var texts = Texts();
        texts[CaseTexts.Judgment] = texts[CaseTexts.Judgment] with { Active = false };
        Assert.False(CaseStatusDesk.OnFor(Settings("201000000088"), texts, From("201000000088")));
    }

    [Theory]
    [InlineData("وحددت جلسة 20/1/2027 لنظرهما معا", true)]
    [InlineData("وحددت جلسة 2027-01-20", true)]
    [InlineData("وحددت جلسة 2027/1/20", true)]
    [InlineData("وحددت جلسة ٢٠/١/٢٠٢٧", true)]
    [InlineData("وحددت جلسة 20-1-27", true)]
    [InlineData("وحددت جلسة 20.01.2027", true)]
    [InlineData("وحددت جلسة 21/1/2027", false)]
    [InlineData("وحددت جلسة 1/20/2027", false)] // month first is not how a court writes it
    [InlineData("وحددت جلسة 20 يناير 2027", false)] // in words: said again, never left out
    [InlineData("ضم الدعوى رقم 450 لسنة 2026", false)]
    [InlineData(null, false)]
    public void The_line_says_the_day_in_any_way_it_is_written(string? line, bool says) =>
        Assert.Equal(says, CaseReply.SaysDay(line, "2027-01-20"));

    [Fact]
    public void The_AI_s_line_with_the_next_hearing_s_day_says_it_once()
    {
        const string line = "المحكمة قررت تضم قضيتك للقضية رقم 450 لسنة 2026 عشان مرتبطين ببعض، وحددت جلسة 20/1/2027 عشان تنظرهم مع بعض.";
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\n" + line,
            CaseReply.Render(Other("2027-01-20"), Texts(), line));
    }

    [Fact]
    public void The_AI_s_line_without_that_day_is_followed_by_the_next_hearing()
    {
        const string line = "المحكمة طلبت من الطرف التاني يقدّم مستند زيادة.";
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\n" + line +
                     "\nالجلسة الجاية يوم الأربع 20/1/2027 الساعة 9 الصبح.\nفي الجلسة الجاية: تقديم مذكرة",
            CaseReply.Render(Other("2027-01-20", requirements: "تقديم مذكرة"), Texts(), line));
    }

    [Fact]
    public void The_fallback_is_followed_by_the_next_hearing_too()
    {
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\n" +
                     "اتسجّل قرار في جلستك. للتفاصيل اكتب أكلم المحامي\nالجلسة الجاية يوم الأربع 20/1/2027.",
            CaseReply.Render(Other("2027-01-20", time: null), Texts(), null));
    }

    [Fact]
    public void No_next_hearing_no_line()
    {
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\n" +
                     "اتسجّل قرار في جلستك. للتفاصيل اكتب أكلم المحامي",
            CaseReply.Render(Other(null), Texts(), null));
    }

    [Fact]
    public void Another_decision_is_as_before()
    {
        // «اتأجلت لجلسة يوم …» says the next hearing itself: no second line
        var adjourned = Other("2027-01-20") with { LastHearing = new LastHearing("2026-12-09", "adjourned", null, false) };
        Assert.Equal("قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية\nجلسة يوم الأربع 9/12/2026:\n" +
                     "اتأجلت لجلسة يوم الأربع 20/1/2027 الساعة 9 الصبح.",
            CaseReply.Render(adjourned, Texts(), null));
    }
}

/// <summary>v1.122: the testers in a conversation (the booking tests' Hazem, with a fake Watheq).</summary>
public sealed partial class BookingFlowTests
{
    private void TestersOnly(string testers, params WatheqAnswer[] answers)
    {
        CaseStatusOn(answers);
        _settings[CaseStatusDesk.SwitchKey] = "false";
        _settings[CaseStatusDesk.TestersKey] = testers;
    }

    [Fact]
    public async Task V122_a_tester_gets_the_case_question_with_the_switch_off()
    {
        TestersOnly(Number, Found(Adjourned));
        await Say("السلام عليكم");

        Assert.Equal([CaseTexts.AskLast4], Keys(await Say("قضيتي وصلت لإيه")));
        var told = await Say("2375");
        Assert.Equal([CaseTexts.Reply], Keys(told));
        Assert.Single(_watheq!.Verified);
    }

    [Fact]
    public async Task V122_a_sender_not_on_the_list_gets_B04_as_before()
    {
        TestersOnly(Hidden, Found(Adjourned)); // another sender is the tester
        await Say("السلام عليكم");

        var d = await Say("قضيتي وصلت لإيه");
        Assert.DoesNotContain(CaseTexts.AskLast4, Keys(d));
        Assert.Contains(TextKeys.ExistingMatter, Keys(d));
        Assert.Empty(_watheq!.Verified);
        Assert.Equal(0, _watheq.ReadyCalls);
    }

    [Fact]
    public async Task V122_an_empty_list_changes_nothing()
    {
        TestersOnly("", Found(Adjourned));
        await Say("السلام عليكم");

        var d = await Say("قضيتي وصلت لإيه");
        Assert.DoesNotContain(CaseTexts.AskLast4, Keys(d));
        Assert.Equal(0, _watheq!.ReadyCalls);
    }

    [Fact]
    public async Task V122_watheq_not_answering_a_tester_still_reaches_the_office()
    {
        TestersOnly(Number, new WatheqAnswer.Unavailable("unreachable"));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");

        var d = await Say("2375");
        Assert.Equal([TextKeys.ExistingMatter], Keys(d));
        Assert.Equal(PendingTask.ExistingClientMessage, Assert.Single(d.Effects!.Tasks).Kind);
    }

    [Fact]
    public async Task V122_his_words_picking_the_current_client_button_ask_the_digits()
    {
        // the server, 2026-12-15: «كنت عايز اعرف تفاصيل قضيتي» under the welcome was read as «📁 أنا موكل حالي» (B-32) and went
        // to the office (v1.116) without the case question
        TestersOnly(Number, Found(Adjourned));
        ClientButtonOn();
        _script["انا احمد كنت عايز اعرف تفاصيل قضيتي"] = new("existing_matter", null, "unknown", null, 0.8, Picked: 3);
        var welcome = await Say("السلام عليكم");
        Assert.Equal("sv:client", welcome.Actions[^1].Interactive!.Choices[2].Id);

        var d = await Say("انا احمد كنت عايز اعرف تفاصيل قضيتي");
        Assert.Equal([CaseTexts.AskLast4], Keys(d));
        Assert.Empty(d.Effects!.Tasks);
        Assert.Equal([CaseTexts.Reply], Keys(await Say("1234")));
    }

    [Fact]
    public async Task V122_the_same_words_from_a_sender_not_on_the_list_go_to_the_office_as_before()
    {
        TestersOnly(Hidden, Found(Adjourned));
        ClientButtonOn();
        _script["انا احمد كنت عايز اعرف تفاصيل قضيتي"] = new("existing_matter", null, "unknown", null, 0.8, Picked: 3);
        await Say("السلام عليكم");

        var d = await Say("انا احمد كنت عايز اعرف تفاصيل قضيتي");
        Assert.Contains(TextKeys.ExistingClientFollow, Keys(d));
        Assert.Equal(PendingTask.ExistingClientMessage, Assert.Single(d.Effects!.Tasks).Kind);
        Assert.Equal(0, _watheq!.ReadyCalls);
    }

    private const string Title = "قضية رقم 1520 لسنة 2026 – محكمة القاهرة الجديدة الابتدائية";

    private void Asks(string words, string? field) =>
        _script[words] = new("existing_matter", null, "unknown", null, 0.9, CaseField: field);

    [Theory]
    [InlineData("قضيتي في محكمة ايه", "court", Title)]
    [InlineData("رقم القضية كام", "case_number", Title)]
    [InlineData("الجلسة الجاية امتى", "next_hearing", Title + "\nالجلسة الجاية يوم الأحد 10/1/2027 الساعة 9 الصبح.")]
    [InlineData("مطلوب مني ايه", "requirements", Title + "\nفي الجلسة الجاية: تقديم أصل عقد البيع")]
    [InlineData("القاضي قال ايه", "last_decision", Title + "\nجلسة يوم الأربع 9/12/2026:\nاتأجلت لجلسة يوم الأحد 10/1/2027 الساعة 9 الصبح.")]
    public async Task V122_after_his_case_one_item_he_asks_is_its_own_lines_only(string words, string field, string expected)
    {
        await CaseTold();
        var calls = _watheq!.CasesCalls + _watheq.Verified.Count;
        Asks(words, field);

        var d = await Say(words);
        Assert.Equal(expected, Assert.Single(d.Actions).Text);
        Assert.Empty(d.Effects?.Tasks ?? []);
        Assert.Equal(calls, _watheq.CasesCalls + _watheq.Verified.Count); // from the cases told: Watheq not asked again
    }

    /// <summary>The server, 2026-12-16: «المطلوب ده م», then «المطلوب ده مطلوب مني انا اوفره ؟», each got the requirements line.</summary>
    [Fact]
    public async Task V122_an_item_already_told_is_never_told_again_the_office_has_it()
    {
        await CaseTold();
        Asks("المطلوب ده م", "requirements");
        Asks("المطلوب ده مطلوب مني انا اوفره ؟", "requirements");
        Asks("الجلسة الجاية امتى", "next_hearing");
        Assert.Equal(Title + "\nفي الجلسة الجاية: تقديم أصل عقد البيع", Assert.Single((await Say("المطلوب ده م")).Actions).Text);

        var d = await Say("المطلوب ده مطلوب مني انا اوفره ؟");
        Assert.DoesNotContain(CaseTexts.Reply, Keys(d));
        Assert.Contains(TextKeys.ExistingMatter, Keys(d));
        Assert.Equal(PendingTask.ExistingClientMessage, Assert.Single(d.Effects!.Tasks).Kind);

        // another item is still told, once
        Assert.Equal(Title + "\nالجلسة الجاية يوم الأحد 10/1/2027 الساعة 9 الصبح.", Assert.Single((await Say("الجلسة الجاية امتى")).Actions).Text);
        Assert.DoesNotContain(CaseTexts.Reply, Keys(await Say("الجلسة الجاية امتى")));
    }

    [Fact]
    public async Task V122_his_case_told_again_lets_each_item_be_told_once_more()
    {
        await CaseTold();
        ClientButtonOn();
        Asks("مطلوب مني ايه", "requirements");
        Assert.Equal([CaseTexts.Reply], Keys(await Say("مطلوب مني ايه")));
        Assert.Equal([CaseTexts.Reply], Keys(await Press("sv:client"))); // the whole case again
        Assert.Equal(Title + "\nفي الجلسة الجاية: تقديم أصل عقد البيع", Assert.Single((await Say("مطلوب مني ايه")).Actions).Text);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("court,next_hearing", "court,next_hearing")]
    [InlineData("court,judge,court", "court")]
    public void V122_the_items_told_are_kept_as_codes(string? stored, string? again) =>
        Assert.Equal(again, CaseFields.Join(CaseFields.Parse(stored)));

    [Fact]
    public async Task V122_an_item_watheq_did_not_give_goes_to_the_office()
    {
        TestersOnly(Number, Found(Reserved)); // reserved for judgment: nothing due from him
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        await Say("1234");
        Asks("مطلوب مني ايه", "requirements");

        var d = await Say("مطلوب مني ايه");
        Assert.Contains(TextKeys.ExistingMatter, Keys(d));
        Assert.Equal(PendingTask.ExistingClientMessage, Assert.Single(d.Effects!.Tasks).Kind);
    }

    [Fact]
    public async Task V122_one_item_asked_first_is_that_item_after_the_digits() // the owner, 2026-12-17: «Yes, fix it»
    {
        TestersOnly(Number, Found(Adjourned));
        Asks("الجلسة الجاية امتى", "next_hearing");
        await Say("السلام عليكم");
        Assert.Equal([CaseTexts.AskLast4], Keys(await Say("الجلسة الجاية امتى")));
        var said = Assert.Single((await Say("1234")).Actions).Text!;
        Assert.StartsWith(Title + "\nالجلسة الجاية", said);
        Assert.DoesNotContain("جلسة يوم الأربع 9/12/2026:", said);
    }

    [Fact]
    public async Task V122_with_two_cases_the_item_of_each_that_has_it()
    {
        TestersOnly(Number, Found(Adjourned, Reserved));
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        await Say("1234");
        Asks("الجلسة الجاية امتى", "next_hearing");
        Asks("مطلوب مني ايه", "requirements");

        Assert.Equal(Title + "\nالجلسة الجاية يوم الأحد 10/1/2027 الساعة 9 الصبح.\n\nملف رقم WTQ-2026-0003\nالجلسة الجاية يوم الأحد 10/1/2027.",
            Assert.Single((await Say("الجلسة الجاية امتى")).Actions).Text);
        Assert.Equal(Title + "\nفي الجلسة الجاية: تقديم أصل عقد البيع", Assert.Single((await Say("مطلوب مني ايه")).Actions).Text);
    }

    [Fact]
    public async Task V122_an_item_half_an_hour_later_asks_the_digits_again()
    {
        await CaseTold();
        _now = _now.AddMinutes(31);
        Asks("الجلسة الجاية امتى", "next_hearing");
        Assert.Equal([CaseTexts.AskLast4], Keys(await Say("الجلسة الجاية امتى")));
    }

    [Theory]
    [InlineData("court", CaseField.Court)]
    [InlineData("case_number", CaseField.CaseNumber)]
    [InlineData("next_hearing", CaseField.NextHearing)]
    [InlineData("requirements", CaseField.Requirements)]
    [InlineData("last_decision", CaseField.LastDecision)]
    public void V122_the_ai_case_field_codes(string code, CaseField field) => Assert.Equal(field, CaseFields.From(code));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("judge")]
    [InlineData("Court")]
    public void V122_a_case_field_outside_the_list_is_none(string? code) => Assert.Null(CaseFields.From(code));

    /// <summary>The server, 2026-12-15: his case told, then two messages about it, each answered with his case again.</summary>
    private async Task CaseTold()
    {
        TestersOnly(Number, Found(Adjourned));
        _texts[TextKeys.Thanks] = new ApprovedText(TextKeys.Thanks, 1, "العفو، تحت أمرك 🙏", 300, true);
        _script["ايه ده ازاي حصل كده"] = new("existing_matter", null, "unknown", null, 0.8);
        _script["انت بتعيد الكلام تاني ليه انتوا مكتب مش كويس"] = new("existing_matter", null, "unknown", null, 0.8);
        _script["شكرا"] = new("thanks_or_closing", null, "unknown", null, 1.0);
        await Say("السلام عليكم");
        await Say("قضيتي وصلت لإيه");
        Assert.Equal([CaseTexts.Reply], Keys(await Say("1234")));
    }

    [Fact]
    public async Task V122_words_about_his_case_after_it_was_told_go_to_the_office_not_the_case_again()
    {
        await CaseTold();
        var calls = _watheq!.CasesCalls + _watheq.Verified.Count;

        var d = await Say("ايه ده ازاي حصل كده");
        Assert.DoesNotContain(CaseTexts.Reply, Keys(d));
        Assert.Contains(TextKeys.ExistingMatter, Keys(d));
        Assert.Equal(PendingTask.ExistingClientMessage, Assert.Single(d.Effects!.Tasks).Kind);

        Assert.DoesNotContain(CaseTexts.Reply, Keys(await Say("انت بتعيد الكلام تاني ليه انتوا مكتب مش كويس")));
        Assert.Equal(calls, _watheq.CasesCalls + _watheq.Verified.Count); // Watheq not asked again
    }

    [Fact]
    public async Task V122_thanks_after_his_case_is_answered_as_thanks()
    {
        await CaseTold();
        var d = await Say("شكرا");
        Assert.DoesNotContain(CaseTexts.Reply, Keys(d));
        Assert.Contains(TextKeys.Thanks, Keys(d));
    }

    [Fact]
    public async Task V122_half_an_hour_later_asking_again_asks_the_digits_again()
    {
        await CaseTold();
        _now = _now.AddMinutes(31);
        Assert.Equal([CaseTexts.AskLast4], Keys(await Say("قضيتي وصلت لإيه")));
    }

    [Fact]
    public async Task V122_the_current_client_button_still_tells_his_case_again()
    {
        await CaseTold();
        ClientButtonOn();
        Assert.Equal([CaseTexts.Reply], Keys(await Press("sv:client")));
    }

    [Fact]
    public async Task V122_watheq_not_ready_a_tester_is_never_asked_his_digits()
    {
        TestersOnly(Number, Found(Adjourned));
        _watheq!.Ready = false;
        await Say("السلام عليكم");

        var d = await Say("قضيتي وصلت لإيه");
        Assert.DoesNotContain(CaseTexts.AskLast4, Keys(d));
        Assert.Contains(TextKeys.ExistingMatter, Keys(d));
    }
}
