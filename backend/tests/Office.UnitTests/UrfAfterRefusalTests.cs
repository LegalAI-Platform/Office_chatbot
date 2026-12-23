using Office.Application.Texts;
using Office.Application.Understanding;
using Office.Application.Urf;

namespace Office.UnitTests;

/// <summary>
/// 2026-12-23 (Chatwoot conversation 660; the owner: «اهم حاجه حل عام»). Refused for no guardian at 10:20, the client asked
/// «يعني مطلوب حد من اهل الزوجه كشاهد؟» at 10:21. The AI read it as a question about the service (office_info), which the
/// closing text after a refusal never covered (B-11.1 lists the other intents), so the Urfi service started a new, empty
/// case: the ages were asked a second and a third time, and the guardian question came back. Every way into an Urfi case
/// ends in StartUrf, so the rule is there: for the refusal's 24 hours, a message about the same Urfi kind never starts the
/// case again empty, whatever the AI read it as. What it changes reopens the refused case with every answer it holds; the
/// rest gets the closing text that says the rule, twice at most, then silence (B-11.1).
/// </summary>
public sealed partial class BookingFlowTests
{
    /// <summary>Every reading of a message about the same Urfi marriage that may reach the Urfi service.</summary>
    public static TheoryData<string, RawClassification> AboutTheSameUrfiMarriage => new()
    {
        // conversation 660, 10:21
        { "يعني مطلوب حد من اهل الزوجه كشاهد ولا ايه بالظبط", new("office_info", "urf_marriage", "unknown", null, 0.75, "urfi", "urf_marriage", InfoTopic: "service_detail") },
        { "عايز أعمل العقد العرفي برضه", new("service_by_name", "urf_marriage", "unknown", null, 0.9, "urfi", "urf_marriage") },
        { "طب العقد العرفي بكام", new("price_question", "urf_marriage", "unknown", null, 0.9, "urfi", "urf_marriage") },
        { "عايز احجز للعرفي", new("consultation_request", "urf_marriage", "unknown", null, 0.9, "urfi", "urf_marriage") },
        { "احنا عايزين نتجوز عرفي", new("describe_matter", "urf_marriage", "unknown", null, 0.9, "urfi", "urf_marriage") },
        { "مش هي وصية على نفسها بعد التلاتين؟", new("legal_question", "urf_marriage", "unknown", null, 0.85, "urfi", "urf_marriage") },
        { "يعني ايه", new("other", "urf_marriage", "unknown", null, 0.8, "urfi", "urf_marriage") },
        { "الشروط ايه للعرفي", new("office_info", "urf_marriage", "unknown", null, 0.8, "urfi", "urf_marriage", InfoTopic: "service_check") },
        { "ممكن تفاصيل العرفي", new("office_info", "urf_marriage", "unknown", null, 0.8, "urfi", "urf_marriage", InfoTopic: "prices") },
    };

    [Theory]
    [MemberData(nameof(AboutTheSameUrfiMarriage))]
    public async Task Urf_after_no_guardian_no_message_about_it_starts_the_case_again_empty(string text, RawClassification read)
    {
        await ToTheRefusal();
        _script[text] = read;

        var keys = Keys(await Say(text));

        Assert.DoesNotContain(TextKeys.UrfAskAges, keys);     // never the first question again
        Assert.DoesNotContain(TextKeys.UrfAskWifePast, keys);
        Assert.DoesNotContain(TextKeys.UrfAskGuardian, keys);
        Assert.Equal(UrfCase.RejectedGuardian, TheCase.State); // one case, still the refused one: no second case
    }

    /// <summary>Every intent the classifier can answer, so an intent added later is covered as well.</summary>
    public static TheoryData<string> EveryIntent()
    {
        var data = new TheoryData<string>();
        foreach (var intent in Enum.GetValues<Intent>())
        {
            data.Add(Classification.Code(intent));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryIntent))]
    public async Task Urf_after_no_guardian_no_reading_at_all_starts_a_second_marriage_case(string intent)
    {
        await ToTheRefusal();
        _script["رسالة عن العرفي"] = new(intent, "urf_marriage", "unknown", null, 0.9, "urfi", "urf_marriage", InfoTopic: "service_detail");

        var keys = Keys(await Say("رسالة عن العرفي"));

        Assert.DoesNotContain(TextKeys.UrfAskAges, keys);
        Assert.Single(_booking.UrfCases, c => c.Kind == UrfCase.Marriage);
    }

    [Fact]
    public async Task Conversation_660_the_question_about_the_rule_gets_the_rule_and_the_ages_are_never_asked_again()
    {
        await ToTheRefusal();
        _script["يعني مطلوب حد من اهل الزوجه كشاهد ولا ايه بالظبط"] =
            new("office_info", "urf_marriage", "unknown", null, 0.75, "urfi", "urf_marriage", InfoTopic: "service_detail");
        _script["مش هي وصية على نفسها بعد التلاتين؟"] = new("legal_question", "urf_marriage", "unknown", null, 0.85, "urfi", "urf_marriage");
        _script["ما انا وضحتلك سنها ٣٦"] = new("other", "urf_marriage", "unknown", null, 0.8, "urfi", "urf_marriage");

        var first = Keys(await Say("يعني مطلوب حد من اهل الزوجه كشاهد ولا ايه بالظبط"));
        Assert.Contains(TextKeys.UrfGuardianClosed, first); // the rule, said

        foreach (var text in new[] { "مش هي وصية على نفسها بعد التلاتين؟", "ما انا وضحتلك سنها ٣٦" })
        {
            var keys = Keys(await Say(text));
            Assert.DoesNotContain(TextKeys.UrfAskAges, keys);
            Assert.DoesNotContain(TextKeys.UrfAgesAgain, keys);
            Assert.DoesNotContain(TextKeys.UrfAskGuardian, keys);
        }

        Assert.Equal((UrfCase.RejectedGuardian, 30, 25, "first", "none"),
            (TheCase.State, TheCase.HusbandAge, TheCase.WifeAge, TheCase.WifePast, TheCase.Guardian));
    }

    [Fact]
    public async Task Urf_after_no_guardian_the_closing_text_comes_twice_at_most_then_silence_and_still_no_new_case()
    {
        await ToTheRefusal();
        _script["عايز أعمل العقد العرفي برضه"] = new("service_by_name", "urf_marriage", "unknown", null, 0.9, "urfi", "urf_marriage");
        _script["طب يعني مفيش حل للعرفي"] = new("office_info", "urf_marriage", "unknown", null, 0.8, "urfi", "urf_marriage", InfoTopic: "service_detail");

        Assert.Equal([TextKeys.UrfGuardianClosed], Keys(await Say("عايز أعمل العقد العرفي برضه")));
        Assert.Contains(TextKeys.UrfGuardianClosed, Keys(await Say("طب يعني مفيش حل للعرفي")));
        var third = Keys(await Say("عايز أعمل العقد العرفي برضه"));
        Assert.DoesNotContain(TextKeys.UrfGuardianClosed, third); // twice at most (B-11.1)
        Assert.DoesNotContain(TextKeys.UrfAskAges, third);
        Assert.Equal(UrfCase.RejectedGuardian, TheCase.State);
    }

    [Fact]
    public async Task Urf_after_no_guardian_a_guardian_named_in_a_new_request_goes_on_from_the_refused_case_with_its_ages()
    {
        await ToTheRefusal();
        _script["عايز أعمل العرفي وأبوها طلع موجود"] = new("service_by_name", "urf_marriage", "unknown", null, 0.9, "urfi", "urf_marriage",
            CaseSaid: [new("guardian", "said", "father")]);

        var keys = Keys(await Say("عايز أعمل العرفي وأبوها طلع موجود"));

        Assert.DoesNotContain(TextKeys.UrfAskAges, keys);
        Assert.Contains(TextKeys.UrfAnswerCorrected, keys); // «تمام، عدّلت الولي…», then the next question (v1.82)
        var goesOn = _booking.UrfCases[^1];
        Assert.Equal((UrfCase.Collecting, 30, 25, "first", "father"), (goesOn.State, goesOn.HusbandAge, goesOn.WifeAge, goesOn.WifePast, goesOn.Guardian));
        Assert.Equal(UrfCase.RejectedGuardian, _booking.UrfCases[0].State); // the refused case stays as it was (v1.72)
    }

    [Fact]
    public async Task Urf_a_refused_marriage_does_not_stop_an_urfi_divorce()
    {
        await ToTheRefusal();

        Assert.Equal([TextKeys.UrfAskCopy], Keys(await Say("عايز طلاق عرفي")));
        Assert.Equal(2, _booking.UrfCases.Count);
    }

    [Fact]
    public async Task Urf_after_the_age_refusal_a_question_about_the_service_does_not_ask_the_ages_again()
    {
        await RefusedForTheAge();
        _script["طب الشروط ايه للعرفي"] = new("office_info", "urf_marriage", "unknown", null, 0.8, "urfi", "urf_marriage", InfoTopic: "service_detail");

        var keys = Keys(await Say("طب الشروط ايه للعرفي"));

        Assert.DoesNotContain(TextKeys.UrfAskAges, keys);
        Assert.Equal(UrfCase.RejectedAge, TheCase.State);
    }
}
