using Office.Application.Booking;
using Office.Application.Conversations;
using Office.Application.Responders;
using Office.Application.Texts;
using Office.Application.Turns;
using Office.Application.Understanding;

namespace Office.UnitTests;

/// <summary>
/// DECISIONS v1.122: Moaz's chat on the server (2026-12-16).
/// - Under the call buttons (WhatsApp, FaceTime, a normal call) he wrote «علي تلفون عادي او جوجل ميتنج». It was not taken (the
///   office offers no Meet).
/// - Then «الميعاد امته» got «اختار من اللي تحت 👇 أو اكتبلي اليوم والساعة» over the call buttons, so he asked «فين المواعيد».
/// The one offered app his words name is his choice, and under the call question the step comes back in its own words.
/// </summary>
public sealed class CallAppTypedTests
{
    private static readonly InteractiveChoice[] Three =
    [
        new(BookingChoice.Call(CallApp.WhatsApp), "🟢 واتساب"), new(BookingChoice.Call(CallApp.FaceTime), "🍏 FaceTime (آيفون)"),
        new(BookingChoice.Call(CallApp.Phone), "📞 مكالمة عادية"),
    ];

    private static string? Id(string words, string? read = null) =>
        TypedChoice.App(Three, read is null ? null : new RawClassification("consultation_request", null, null, null, 0.9, CallApp: read), words)?.Id;

    [Theory]
    [InlineData("علي تلفون عادي او جوجل ميتنج", CallApp.Phone)] // Meet is not offered: the one offered app he names
    [InlineData("تليفون عادي", CallApp.Phone)]
    [InlineData("على الواتس", CallApp.WhatsApp)]
    [InlineData("فيس تايم", CallApp.FaceTime)]
    [InlineData("عندي ايفون", CallApp.FaceTime)]
    [InlineData("واتساب او تليفون", null)]          // two offered apps: not the code's to pick
    [InlineData("مش واتساب", null)]                 // says no: the AI's to read
    [InlineData("الواتس ببلاش؟", null)]             // asks: the AI's to read
    [InlineData("جوجل ميت", null)]                  // only an app the office does not offer
    [InlineData("الميعاد امته انا متاح الان", null)]
    public void The_one_offered_app_his_words_name_is_his_choice(string words, string? app) =>
        Assert.Equal(app is null ? null : BookingChoice.Call(app), Id(words));

    [Fact]
    public void The_app_the_ai_read_comes_first_when_it_is_offered()
    {
        Assert.Equal(BookingChoice.Call(CallApp.Phone), Id("مش واتساب، عادي", CallApp.Phone));
        Assert.Equal(BookingChoice.Call(CallApp.Phone), Id("علي تلفون عادي او جوجل ميتنج", CallApp.Meet)); // Meet not offered: the words
    }

    [Fact]
    public void Nothing_is_taken_when_the_call_question_is_not_waiting() =>
        Assert.Null(TypedChoice.App([new("svc:menu", "خدمات المكتب")], null, "تليفون عادي"));
}

public sealed partial class BookingFlowTests
{
    private async Task AtTheCallQuestion()
    {
        V149On();
        UnderstandingOn();
        _texts[TextKeys.BookingStepAgain] = new ApprovedText(TextKeys.BookingStepAgain, 1, "اختار من اللي تحت أو اكتب اليوم والساعة", 300, true);
        _texts[TextKeys.BookingCallAgain] = new ApprovedText(TextKeys.BookingCallAgain, 1, "المواعيد بعد ما تختار المكالمة 👇", 300, true);
        await ToTheOffer();
        Assert.Equal([TextKeys.AskCallAppPhone], Keys(await Press(BookingChoice.Mode(BookingService.PhoneVideo))));
    }

    [Fact]
    public async Task V122_moazs_words_under_the_call_buttons_take_the_normal_call_and_show_the_times()
    {
        await AtTheCallQuestion();
        _script["علي تلفون عادي او جوجل ميتنج"] = new("consultation_request", null, "unknown", null, 0.9, CallApp: CallApp.Meet);

        var times = await Say("علي تلفون عادي او جوجل ميتنج");
        Assert.Contains(TextKeys.BookingChooseSlot, Keys(times));
        var first = times.Actions.Single(a => a.Interactive is not null).Interactive!.Choices[0].Id;
        Assert.Equal(CallApp.Phone, BookingChoice.Parse(first)!.App);
    }

    [Fact]
    public async Task V122_asking_for_the_times_under_the_call_question_hears_they_come_after_it_then_the_office()
    {
        await AtTheCallQuestion();
        _script["الميعاد امته انا متاح الان"] = new("consultation_request", null, "unknown", null, 0.9);
        _script["فين المواعيد"] = new("consultation_request", null, "unknown", null, 0.9);

        Assert.Equal([TextKeys.BookingCallAgain, TextKeys.AskCallAppPhone], Keys(await Say("الميعاد امته انا متاح الان")));
        var last = await Say("فين المواعيد"); // asked again once, then the office
        Assert.Equal(PendingTask.UnclearMessage, Assert.Single(last.Effects!.Tasks).Kind);
        Assert.DoesNotContain(TextKeys.AskCallAppPhone, Keys(last));
    }

    [Fact]
    public async Task V122_without_its_text_the_call_question_comes_back_as_before()
    {
        await AtTheCallQuestion();
        _texts.Remove(TextKeys.BookingCallAgain);
        _script["الميعاد امته"] = new("consultation_request", null, "unknown", null, 0.9);
        Assert.Equal([TextKeys.BookingStepAgain, TextKeys.AskCallAppPhone], Keys(await Say("الميعاد امته")));
    }
}
