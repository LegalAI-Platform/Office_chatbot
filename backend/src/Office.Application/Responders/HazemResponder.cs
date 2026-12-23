using Office.Application.Booking;
using Office.Application.CaseStatus;
using Office.Application.Conversations;
using Office.Application.Ratings;
using Office.Application.Reminders;
using Office.Application.Services;
using Office.Application.Texts;
using Office.Application.Turns;
using Office.Application.Understanding;
using Office.Application.Urf;
using Office.Application.Writing;
using Office.Domain.Clients;
using Office.Domain.Common;
using Office.Domain.Tasks;

namespace Office.Application.Responders;

/// <summary>
/// Hazem: understands the turn (AI classification only) and answers from approved texts only.
/// TASK 04: the conversation flow. TASK 05a: who is writing (B-14 lists, B-04 existing clients,
/// B-14.4 roles), where they came from (B-13), the topic (B-25), insults (S-01), real tasks (S-05).
/// TASK 08: booking (B-08, B-09, B-15) when <paramref name="booking"/> is there, booking.enabled is
/// true and its texts are approved; otherwise the consultation offer as before.
/// v1.31: a returning client's new request (B-01.7, <paramref name="history"/>) and the service rating's answers (B-26,
/// <paramref name="ratings"/>).
/// v1.41 (TASK 17): the everyday replies in the writer's words (<paramref name="writer"/>, seeing <paramref name="chat"/>), when
/// hazem.conversational is on; every sentence checked by code (<see cref="ReplyGuard"/>).
/// </summary>
public sealed class HazemResponder(
    IConversationStore conversations,
    IIntentClassifier classifier,
    IApprovedTexts approvedTexts,
    IClientLists lists,
    TimeProvider clock,
    BookingDesk? booking = null,
    ServiceDesk? services = null,
    UrfDesk? urf = null,
    IIntakeHistory? history = null,
    IRatingStore? ratings = null,
    IUrgentCalls? urgentCalls = null,
    IReplyWriter? writer = null,
    IConversationHistory? chat = null,
    IReplyReviewer? reviewer = null,
    CaseStatusDesk? caseStatus = null) : ITurnResponder
{
    /// <summary>
    /// TASK 10 (v1.14): the written services run (an order from the request to the delivery) only when every
    /// one of their texts is approved; otherwise a service named by the client is answered as before.
    /// </summary>
    public static IReadOnlyList<string> ServiceTextKeys { get; } =
    [
        TextKeys.ServiceFilesReceived, TextKeys.ServicePriced, TextKeys.ServicePriceReminder, TextKeys.ServicePriceExpired,
        TextKeys.ServiceReceiptReceived, TextKeys.ServiceStarted, TextKeys.ServiceDelivered, TextKeys.ServicePaymentPartial,
        TextKeys.ServicePaymentNotReceived, TextKeys.ServiceClosed, TextKeys.ReceiptSendImage,
    ];

    /// <summary>
    /// TASK 11 (v1.15): the Urfi questions run (B-11, from the request to the lawyer's review) only with the booking on
    /// and every one of their texts approved; otherwise a Urfi request is answered as before.
    /// </summary>
    public static IReadOnlyList<string> UrfTextKeys { get; } =
    [
        TextKeys.UrfAskAges, TextKeys.UrfUnderAge, TextKeys.UrfAskWifePast, TextKeys.UrfAskGuardian, TextKeys.UrfNoGuardian,
        TextKeys.UrfAskWitnesses, TextKeys.UrfAskCopy, TextKeys.UrfAskAgreed, TextKeys.UrfAskChildren, TextKeys.UrfConfirmed,
        TextKeys.UrfAgesAgain, TextKeys.UrfChooseSlot, TextKeys.UrfSendDocuments, TextKeys.UrfDocumentsReceived, TextKeys.UrfRejected,
        TextKeys.BtnUrfFirst, TextKeys.BtnUrfDivorced, TextKeys.BtnUrfWidow, TextKeys.BtnUrfGuardianList, TextKeys.BtnUrfFather,
        TextKeys.BtnUrfBrother, TextKeys.BtnUrfUncle, TextKeys.BtnUrfNoGuardian, TextKeys.BtnUrfWitnessOffice, TextKeys.BtnUrfWitnessOwn,
        TextKeys.BtnYes, TextKeys.BtnNo,
    ];

    /// <summary>The booking runs only when every one of its texts is approved: never half a conversation.</summary>
    /// TASK 09 (1.13): the hold, the receipt and the refund texts too; booking_confirmed (1.4) is no longer used.
    public static IReadOnlyList<string> BookingTextKeys { get; } =
    [
        TextKeys.BtnBookPhoneVideo, TextKeys.BtnBookOffice, TextKeys.BookingChooseSlot,
        TextKeys.BtnSlotsList, TextKeys.BtnMoreSlots, TextKeys.BookingSlotTaken, TextKeys.BookingNoSlots, TextKeys.BookingUnavailable,
        TextKeys.BookingUrgentNoneToday, TextKeys.BookingExisting, TextKeys.BtnReschedule, TextKeys.BtnCancelBooking,
        TextKeys.BookingRescheduled, TextKeys.BookingCancelled, TextKeys.BtnRefund, TextKeys.BookingRefundRequested,
        TextKeys.BookingCancelledByOffice,
        TextKeys.BookingHold, TextKeys.BookingHoldReminder, TextKeys.BookingPaid, TextKeys.BookingHoldExpired, TextKeys.BookingHoldLate,
        TextKeys.BookingHoldOne, TextKeys.BookingHoldCancelled, TextKeys.BookingOfficeUnpaid, TextKeys.ReceiptSendImage,
        TextKeys.ProofReceivedAgain, TextKeys.PaymentPartial, TextKeys.PaymentNotReceived, TextKeys.RefundFull, TextKeys.RefundNone,
        TextKeys.RefundCompleted,
        TextKeys.AskCallApp, TextKeys.BtnAppWhatsApp, TextKeys.BtnAppFaceTime, TextKeys.BtnAppMeet, // 1.25 (B-23)
        TextKeys.BookingConfirmedCall, TextKeys.BookingConfirmedOffice,
    ];

    /// <summary>v1.39 (TASK 16): the situation replies run only when every one of their texts is approved.</summary>
    public static IReadOnlyList<string> SituationTextKeys { get; } =
    [
        TextKeys.SituationUrgent, TextKeys.SituationHeld, TextKeys.SituationConfirmed, TextKeys.SituationOrder, TextKeys.SituationTopic,
    ];

    /// <summary>v1.39 (the forbidden rule 2): the answers to a general message, never the same twice in a row.</summary>
    /// <summary>v1.49: the consultation offer in its wordings (with the urgent line by day or by night) and the case offer.</summary>
    private static readonly string[] OfferKeys =
        [TextKeys.ConsultationOffer, TextKeys.CaseOffer, TextKeys.ConsultationOfferUrgentDay, TextKeys.ConsultationOfferUrgentNight];

    private static bool IsOffer(string key) => OfferKeys.Contains(key);

    /// <summary>
    /// v1.122 (the owner: «Yes, fix it», 2026-12-17): what he asks about his case before he is proved («قضيتي بتاعت يوم 16/11 حصل
    /// فيها ايه»), kept with the question for his digits and answered after it. Null: he asked in general.
    /// </summary>
    private static CaseAsk? FirstAsk(Classification? classification, Turn turn) =>
        classification?.Call?.Answer is { } a && CaseFields.From(a.CaseField) is { } field
            ? new CaseAsk(field, AiInput.Build(turn), a.HearingPicks)
            : null;

    /// <summary>v1.90: a greeting opens a reply; it answers nothing he asked («السلام عليكم، لازم شهود؟»).</summary>
    private static bool IsGreeting(string key) => key.StartsWith("greet_", StringComparison.Ordinal);

    /// <summary>
    /// v1.39: the office's lists that are never said in the writer's words (the services, its practice areas, its prices),
    /// watched as the everyday texts are (v1.111: these are the everyday texts, <see cref="Conversational.MayWrite"/>).
    /// </summary>
    private static readonly HashSet<string> OfficeLists = [TextKeys.ServicesMenu, TextKeys.OfficePracticeAreas, TextKeys.OfficePrices];

    /// <summary>v1.111: an everyday text: one the writer may say in its words, or one of the office's lists.</summary>
    private static bool Everyday(string key) => Conversational.MayWrite(key) || OfficeLists.Contains(key);

    /// <summary>
    /// v1.39 (TASK 16, the forbidden rule 2): a typed message whose whole answer (the greeting in kind aside) is what the
    /// client got last time is never answered with the same words again; a new part (the address he asked) makes a new answer.
    /// v1.111 (Ahmed Amin's chat, 2026-11-14: «عقد ايجار هكتب عقد ايجار» under «صياغة العقد بتبدأ من 3,000 جنيه… ابعتلي أي
    /// تفاصيل» got that very text again, four times in all; the owner: «General fix»): it watched a list of 20 texts and the
    /// contract's was not on it. Now every everyday text (each one the writer may say in its words, and the office's lists),
    /// and the AI's reading leads: with the writer on, the same step is said in new words that first answer what he just wrote
    /// (<see cref="Plan.Repeated"/>, the same buttons under it); the writer off, or a list → «معلش لو مش واضح…» with the
    /// services and a person (v1.39), as when the writer cannot say it anew. Told again as it is: his situation when he asks it
    /// («فاكرني؟», the caller), the offer's buttons after «عايز احجز» (v1.45), a question the flow asks again on purpose (its
    /// «again» words, a question of choices: v1.46, v1.47, v1.66), and a turn whose words reached the office (a task: his
    /// question or his matter is new). The texts that go as approved (where to pay, a confirmation, the questions the flow
    /// reads) are told again when the flow needs them, as before.
    /// </summary>
    private static void NotTwiceInARow(Plan plan, ClientSituation situation, IReadOnlyDictionary<string, ApprovedText> texts,
        bool wantsToBook, bool writes)
    {
        var said = plan.Steps.Where(s => !IsGreeting(s.Key)).ToList();
        if (said.Count == 0 || !said.All(s => situation.RepliedLast(s.Key)) || !said.Any(s => Everyday(s.Key)) || plan.Tasks.Count > 0)
        {
            return;
        }

        // v1.45 (TASK 18): «عايز احجز» after the offer wants its two buttons again (the writer says them differently), not the
        // services-or-a-person question
        if (wantsToBook && said.Any(s => IsOffer(s.Key)))
        {
            return;
        }

        if (said.Any(s => s.Key.EndsWith("_again", StringComparison.Ordinal) || Conversational.IsChoiceQuestion(s.Key)))
        {
            return; // asked again on purpose: the flow's own words for it
        }

        if (writes && said.All(s => Conversational.MayWrite(s.Key)))
        {
            plan.Repeated = true;
            return;
        }

        RepeatChoice(plan, texts);
    }

    /// <summary>
    /// v1.115: the replies that tell the client the office will answer or contact him (B-06's promises of a person). The lawyer's
    /// calls (the booked and the urgent ones) keep their own times and are not here.
    /// </summary>
    internal static readonly IReadOnlySet<string> OfficeAnswersKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        TextKeys.HumanRequest, TextKeys.HandoffWaiting, TextKeys.ServiceDetail, TextKeys.ExistingMatter, TextKeys.UrfRequest,
        TextKeys.BookingNoSlots, TextKeys.BookingUnavailable, TextKeys.BookingRefundRequested, TextKeys.BookingCancelled,
        TextKeys.RatingLow, TextKeys.ColleagueReceived, TextKeys.PressReceived, TextKeys.VendorReceived,
        TextKeys.ExistingClientFollow, // v1.116
    };

    /// <summary>
    /// v1.115 (the owner, of «تمام، بلّغت المكتب… وحد من المكتب هيرد على حضرتك هنا» at 21:52: «هو حد اصلا من المكتب هيرد عليه
    /// دلوقتي؟ المفروض يقول له بكره، صح كده؟ يعني على حسب المواعيد»): a reply that promises him a person, when the office does not
    /// answer within the hour (B-06 with the office's hours: its last hour, after it, before it opens), is followed by when it
    /// answers: «المكتب بيرد من 10 الصبح لـ 8 بالليل، فحد من المكتب هيرد على حضرتك هنا بكرة من الساعة 10 الصبح 🙏» («النهارده»
    /// before the opening, B-07). As approved, word for word, never in the writer's words: it is a time. Only after a promise that
    /// is sent: a promise whose text is off in «النصوص» sends nothing, so its time is never sent alone.
    /// </summary>
    private static void OfficeAnswersWhen(Plan plan, IReadOnlyDictionary<string, ApprovedText> texts)
    {
        if (!plan.Steps.Any(s => OfficeAnswersKeys.Contains(s.Key) && texts.TryGetValue(s.Key, out var promise) && promise.Active)
            || plan.Steps.Any(s => s.Key is TextKeys.OfficeAnswersLater or TextKeys.OfficeAnswersLastHour)
            || OfficeHours.NextAnswer(plan.Now, plan.OfficeWindow) is not { } opens
            || !texts.TryGetValue(TextKeys.OfficeAnswersLater, out var t) || !t.Active)
        {
            return;
        }

        // v1.117 (the owner, of the line at 19:10: «المكتب بيرد من 10 الصبح لـ 8 بالليل… بكرة», «ماشي، انا موافق»): in its last
        // hour the office is still open, so the client hears it may still answer today, then tomorrow at the opening. Off in
        // «النصوص»: the line of v1.115 as before.
        var key = OfficeHours.InLastHour(plan.Now, plan.OfficeWindow)
                  && texts.TryGetValue(TextKeys.OfficeAnswersLastHour, out var last) && last.Active
            ? TextKeys.OfficeAnswersLastHour
            : TextKeys.OfficeAnswersLater;
        var hours = plan.OfficeWindow ?? OfficeHours.Default;
        plan.Say(key, Fill: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["opens"] = BookingWords.Clock(hours.Start),
            ["closes"] = BookingWords.Clock(hours.End),
            ["day"] = BookingWords.Day(opens, plan.Now),
        });
    }

    /// <summary>v1.39: «معلش لو مش واضح، تحب تشوف خدمات المكتب، ولا تكلم حد من المكتب؟» in place of the answer (the greeting in kind kept).</summary>
    private static bool RepeatChoice(Plan plan, IReadOnlyDictionary<string, ApprovedText> texts)
    {
        if (!texts.TryGetValue(TextKeys.RepeatChoice, out var t) || !t.Active)
        {
            return false;
        }

        plan.Repeated = false;
        plan.Steps.RemoveAll(s => !IsGreeting(s.Key) && Everyday(s.Key)); // a text that goes as approved stays (where to pay)
        plan.Ask(TextKeys.RepeatChoice, new ReplyChoices(InteractivePayload.Buttons,
        [
            new ReplyChoice(ServiceRow.Id(ServiceRow.Menu), TextKeys.BtnServicesList),
            new ReplyChoice(ServiceRow.Id(ServiceRow.Human), TextKeys.BtnTalkToOffice),
        ]));
        return true;
    }

    /// <summary>v1.39 (3.6): the next of a text's wordings after the one the client got last (the first one otherwise).</summary>
    private static string InTurn(ClientSituation situation, params string[] wordings)
    {
        var last = Array.FindLastIndex(wordings, situation.RepliedLast);
        return wordings[(last + 1) % wordings.Length];
    }

    public const string ResponderName = "hazem";

    /// <summary>Numbers Hazem answers while hazem.open_to_all is false (CLAUDE.md: test numbers only).</summary>
    public const string RecipientsKey = "hazem.recipients";

    /// <summary>
    /// While Hazem answers test numbers only: the client's key (a number or a BSUID) or, v1.37 (TASK 15), his WhatsApp
    /// username written as «@username» (a BSUID cannot be read on the phone).
    /// </summary>
    public static bool IsTestRecipient(HazemSettings settings, Turn turn) => IsListed(settings, RecipientsKey, turn);

    /// <summary>
    /// The sender is named in a comma-separated setting (hazem.recipients; v1.122, hazem.case_status_testers): his key (a number
    /// or a BSUID) or his WhatsApp username written as «@username».
    /// </summary>
    public static bool IsListed(HazemSettings settings, string key, Turn turn)
    {
        var list = settings.List(key);
        return list.Contains(turn.WaId)
               || turn.ContactUsername is { Length: > 0 } u && list.Any(x => string.Equals(x, "@" + u, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>true only when the owner opens Hazem to every client.</summary>
    public const string OpenToAllKey = "hazem.open_to_all";

    /// <summary>B-12 «موظف» hands over (true) or stays a task (false, until the panel, TASK 07).</summary>
    public const string HandoffEnabledKey = "handoff.enabled";

    /// <summary>B-13: codes put in wa.me links.</summary>
    public const string LinkCodesKey = "source.link_codes";

    public string Name => ResponderName;

    public async Task<TurnDecision> DecideAsync(Turn turn, HazemSettings settings, CancellationToken ct)
    {
        // v1.81 (Ahmed Amin's photos): several photos sent at once come as one image message each, and also as WhatsApp's
        // album wrapper, which Meta reports as «unsupported» (type album). The wrapper is no message of his: it never gets the
        // «not supported» answer. A turn that is only the wrapper gets nothing.
        if (turn.Messages.Any(IsAlbumWrapper))
        {
            turn = turn with { Messages = [.. turn.Messages.Where(m => !IsAlbumWrapper(m))] };
            if (turn.Messages.Count == 0)
            {
                return new TurnDecision(ResponderName, [], null, ["album wrapper only: no reply"]);
            }
        }

        // v1.33 (B-09): the urgent alert's buttons («شوف التحويل», then «التحويل تمام، هكلمه» or «فيه مشكلة»), from whoever got the
        // template (the lawyer or the manager, on the lawyer's list or not a client at all): read by code before anything else,
        // never the AI, and no reply in this turn: the urgent desk sends what each press needs (IUrgentCalls).
        if (urgentCalls is not null && UrgentButtons.In(turn) is { } press)
        {
            var decided = await urgentCalls.PressAsync(press, turn.WaId, turn.TurnId, ct);
            return new TurnDecision(ResponderName, [], null, [$"urgent press {press.Kind}: {(decided ? "decided" : "no decision")}"]);
        }

        if (!settings.Flag(OpenToAllKey) && !IsTestRecipient(settings, turn))
        {
            return new TurnDecision(ResponderName, []);
        }

        var now = clock.GetUtcNow();
        var list = await lists.FindAsync(turn.WaId, ct);
        var state = await conversations.LoadAsync(turn.WaId, ct);
        var firstContact = state is null;
        if (state is null)
        {
            var person = Person.New(WaId.From(turn.WaId));
            // B-01.5: a listed existing client with a full name is a known number: no name question.
            if (list.ExistingClient?.Name is { } listed && PersonName.TryParse(listed, out var name)) // v1.29: any listed name
            {
                person.GiveName(name);
            }

            state = new ClientState(person, Conversation.Start(person), Intake.Open(person));
        }

        RecordSource(state.Person, turn, settings, now);

        var plan = new Plan(now);
        var withStaff = state.Conversation.State == ConversationState.HumanHandoff;
        Check(state.Conversation.ClientWroteAt(now)); // B-12: 12 hours after the staff
        var backFromStaff = withStaff && state.Conversation.State == ConversationState.BotActive; // v1.117: «معاك حازم تاني…»
        Classification? classification = null;
        IReadOnlyList<string>? lastReplyKeys = null; // v1.66: what Hazem said last turn (with understanding v2 on), for the writer
        string? pastWords = null; // v1.91: his appointment that passed, for the writer (with the switch on)
        UrfCase? urfToSave = null; // TASK 18: saved with the turn, after the person and the intake (a first message may open it)
        var texts = await approvedTexts.GetActiveAsync(settings, ct);
        var bookingSettings = BookingSettings.From(settings);
        var bookingOn = booking is not null && bookingSettings.Enabled && BookingTextKeys.All(k => texts.TryGetValue(k, out var t) && t.Active);
        // v1.33 (B-09): the urgent call-back with the booking on and every one of its texts approved; otherwise urgent as in 1.32.
        var urgentOn = bookingOn && UrgentTexts.Keys.All(k => texts.TryGetValue(k, out var t) && t.Active);
        if (urgentOn && texts.TryGetValue(TextKeys.ConsultationOfferUrgentDay, out var urgentLine) && urgentLine.Active)
        {
            plan.HoursNow = await booking!.HoursNowAsync(now, ct); // v1.49: the offer says when the urgent call comes
            plan.UrgentNightOn = texts.TryGetValue(TextKeys.ConsultationOfferUrgentNight, out var night) && night.Active;
        }

        bool Active(string key) => texts.TryGetValue(key, out var t) && t.Active;
        plan.PhoneCallOn = Active(TextKeys.AskCallAppPhone) && Active(TextKeys.BtnAppPhone) && Active(TextKeys.BtnAppsList);
        plan.CallAgainOn = Active(TextKeys.BookingCallAgain); // v1.122
        plan.OfficeWindow = bookingSettings.OfficeWindow; // v1.115: B-06 with the office's hours
        plan.AskNeedOn = Active(TextKeys.AskNeed) && Active(TextKeys.BtnServicesList) && Active(TextKeys.BtnTalkToOffice);
        plan.ClientButtonOn = Active(TextKeys.BtnExistingClient) && Active(TextKeys.ExistingClientFollow); // v1.116
        plan.UrgentButtonOn = Active(TextKeys.BtnBookUrgent);
        plan.CaseAnswersOn = new[] { TextKeys.UrfGuardianCan, TextKeys.UrfOptionCan, TextKeys.UrfGuardianCannot, TextKeys.UrfAgeCannot, TextKeys.UrfGuardianClosed, TextKeys.BtnYes, TextKeys.BtnNo }.All(Active); // v1.84
        plan.GuardianNeededOn = Active(TextKeys.UrfGuardianNeeded); // v1.86
        plan.WitnessesNeededOn = Active(TextKeys.UrfWitnessesNeeded); // v1.90
        plan.QuestionLaterOn = Active(TextKeys.UrfQuestionLater); // v1.90
        plan.GuardianOtherOn = Active(TextKeys.UrfAskGuardianOther); // v1.87
        plan.PastTimeOn = Active(TextKeys.SituationPast); // v1.99
        // v1.84 (TASK 20): the switch; off is the Urfi case exactly as v1.81
        plan.CaseSaidOn = settings.Flag(UnderstandingV2.SwitchKey) && settings.Flag(UrfCaseSaid.SwitchKey);
        // TASK 12 (B-18): the reminders run whenever their texts are approved, the booking from WhatsApp on or off.
        var remindersOn = booking is not null && ReminderTexts.Keys.All(k => texts.TryGetValue(k, out var t) && t.Active);
        // v1.121 (B-04.1): «قضيتي وصلت لإيه» answered from Watheq, with hazem.case_status on and its texts approved; off: B-04 as before.
        // v1.122: the switch off, the senders in hazem.case_status_testers have it all the same (a test on the live server).
        var caseOn = caseStatus is not null && CaseStatusDesk.OnFor(settings, texts, turn);
        var caseUsage = new List<Costs.AiUsage>();
        var caseNotes = new List<string>();
        if (caseOn && CaseInput.IsTalkToLawyer(turn))
        {
            // the words the case answers tell him to write: the office at once, as «أكلم حد من المكتب» (sv:human), never a guess
            turn = turn with
            {
                Messages = [turn.Messages[^1] with
                {
                    Type = MessageType.Interactive, Text = null,
                    Interactive = new Interactive("button_reply", ServiceRow.Id(ServiceRow.Human), "أكلم المحامي"),
                }],
            };
        }

        var servicesOn = services is not null && ServiceTextKeys.All(k => texts.TryGetValue(k, out var t) && t.Active);
        if (servicesOn && !list.Blocked)
        {
            // The client wrote: the 24-hour window is open again for the price, the work started or the file that could not reach him.
            await services!.RetryNoticesAsync(state.Person.Id, ct);
        }

        if (list.Blocked)
        {
            // B-14.1: a blocked number is silent for good; messages are still stored.
            if (state.Conversation.State == ConversationState.BotActive)
            {
                Check(state.Conversation.Mute(Actor.System));
            }
        }
        else if (state.Conversation.HazemMayAnswer && !firstContact && ratings is not null && await RatingTurnAsync(turn, state, plan, now, ct))
        {
            // v1.31 (B-26): a row of the rating's list, or the reason after «يحتاج للتحسين»: answered by code, nothing else.
        }
        else if (caseOn && state.Conversation.HazemMayAnswer && !firstContact
                 && await CaseTurnAsync(turn, list, settings, texts, plan, now, caseUsage, caseNotes, ct))
        {
            // v1.121 (B-04.1): his answer to the case question waiting (the 4 digits, his phone, the case he picks), or
            // «📁 أنا موكل حالي»: read by code, never the AI (his national ID's digits never reach it)
        }
        else if (state.Conversation.HazemMayAnswer)
        {
            // v1.31 (B-01.7): a known client whose request is finished starts a new one, the name kept («أهلًا بحضرتك تاني»).
            var returning = false;
            if (!firstContact && history is not null && await FreshIntakeAsync(turn, state, list, settings, now, ct) is { } fresh)
            {
                state = fresh;
                returning = true;
            }

            var urfOn = urf is not null && bookingOn && UrfTextKeys.All(k => texts.TryGetValue(k, out var t) && t.Active);
            IReadOnlyList<UrfCase> urfOpen = urfOn ? await urf!.OpenAsync(state.Person.Id, ct) : [];
            var urfCase = urfOpen.FirstOrDefault();
            // v1.20 (B-11.1): an age refusal in the last 24 hours, when its closing text is approved; v1.71: or no guardian
            var ageRefusal = urfOn && await urf!.AgeRefusalAsync(state.Person.Id, now, ct) is { } refused
                             && texts.TryGetValue(refused.ClosingKey, out var closing) && closing.Active
                ? refused
                : null;
            // v1.39 (TASK 16): what the client has with the office, read before every reply (his last answer too, for the
            // forbidden rule 2 and the wordings in turn); the situation replies only when their texts are approved.
            var facts = !firstContact && history is not null ? await history.SituationAsync(state.Person.Id, turn.WaId, now, ct) : SituationFacts.Empty;
            var situation = SituationTextKeys.All(k => texts.TryGetValue(k, out var st) && st.Active)
                ? ClientSituation.From(facts)
                : new ClientSituation(SituationKind.None, facts);
            // v1.52 (phase 1): understanding v2 (the whole chat, his stance, the other questions); off is Hazem exactly as before
            var understanding = settings.Flag(UnderstandingV2.SwitchKey);
            lastReplyKeys = understanding ? situation.Facts.LastReplyKeys : null;
            // v1.99: told to him («لحضرتك»): the writer copied «مفيش ميعاد تاني محجوز ليه», which reads as «why?»
            pastWords = PastSaid(situation, settings, toHim: true) is { } passed
                ? passed + (situation.Kind == SituationKind.None ? "، ومفيش ميعاد تاني محجوز لحضرتك" : "")
                : null;
            // v1.97 (the owner's chat: «💬 أحكي مشكلتي» pressed with «يسطا انا بحبك» typed got «احكيلي الموضوع», his words dropped;
            // Ahmed Amin's: «خدمات المكتب» with «عايز اتجوز عرفي» got the services list): a services button pressed with words typed
            // in the same turn is read by the AI as what he wrote, the button's title first, so the reply follows both. Switch off:
            // as v1.81, the button alone.
            var pressWithWords = false;
            if (understanding && plan.CaseSaidOn && chat is not null
                && turn.Messages.FirstOrDefault(m => ServiceRow.Parse(m.Interactive?.Id) is not null && m.Interactive?.Title is { Length: > 0 }) is { } pressMsg
                && turn.Messages.Any(m => m.Type == MessageType.Text && m.Interactive is null && m.Button is null && m.Text?.Any(char.IsLetter) == true))
            {
                turn = turn with
                {
                    Messages = [.. turn.Messages.Select(m => ReferenceEquals(m, pressMsg)
                        ? m with { Type = MessageType.Text, Interactive = null, Text = pressMsg.Interactive!.Title }
                        : m)],
                };
                pressWithWords = true;
            }

            var flow = new Flow(turn, state, list, null, plan, settings.Flag(HandoffEnabledKey), bookingOn ? bookingSettings : null, servicesOn,
                urfOn, urfOpen, ageRefusal: ageRefusal, urgentOn: urgentOn, situation: situation, understanding: understanding);
            var freeText = false;
            // v1.47 (B-32): words typed while Hazem's buttons or list rows wait. The AI reads them with the choices in its context;
            // a choice they pick (or a day or a time asked on a list of times) is answered as its press, by the code, like
            // every press below. Anything else goes on with that reading (no second call).
            Classification? typedReading = null;
            IReadOnlyList<string>? clientWords = null; // v1.87: his own messages the AI read (the quote check)
            if (!firstContact && chat is not null && !pressWithWords && situation.Facts.Waiting is { Count: > 0 } waiting
                && turn.Messages.All(m => m.Interactive is null && m.Button is null) && FileIn(turn) is null
                && AiInput.Build(turn) is { } typedWords && !Courtesy.Read(typedWords).EndsTheChat)
            {
                // v1.65: words that are one of the choices (its title, or its number) are that choice, by the code: no AI call
                // v1.79 (the sweep: «عايز مقابلة في المكتب» under the welcome took «خدمات المكتب» by its shared word «المكتب»): with
                // understanding on, the code takes only the choice's own words or its number; a guess from one shared word is
                // the AI's to make, read with the chat, and the code's only when the AI cannot answer
                var typedPress = TypedChoice.ByWords(waiting, typedWords, guess: !understanding, more: !plan.CaseSaidOn);
                if (typedPress is null)
                {
                    (var understood, clientWords) = await WithContextAsync(turn, typedWords, situation, settings, ct);
                    typedReading = Backstop.Apply(Classification.From(await classifier.ClassifyAsync(understood, settings, ct), settings), typedWords);
                    var raw = typedReading.Call?.Answer;
                    typedPress = TypedChoice.Picked(waiting, raw);
                    if (typedPress is null && understanding && typedReading.IsFallback)
                    {
                        typedPress = TypedChoice.ByWords(waiting, typedWords);
                    }

                    // v1.122 (Moaz, 2026-12-16: «علي تلفون عادي او جوجل ميتنج» under the call buttons, never taken): the one app he
                    // names among the buttons is his choice, then the times
                    if (typedPress is null && bookingOn)
                    {
                        typedPress = TypedChoice.App(waiting, raw, typedWords);
                    }

                    // v1.79 (the sweep: «لا خليها فيس تايم» under the times of a WhatsApp call got «هسجلها FaceTime» and nothing
                    // changed): the call he wants now is taken, said back, and its times come again for it
                    if (typedPress is null && bookingOn && raw?.CallApp is { } app && CallApp.ByShort(CallApp.Short(app)) == app
                        && waiting.Select(c => BookingChoice.Parse(c.Id)).FirstOrDefault(p => p is { Kind: 's' or 'n' }) is { } shown
                        && shown.Service?.Code == BookingService.PhoneVideo.Code && (shown.App ?? CallApp.WhatsApp) != app)
                    {
                        typedPress = new Interactive("button_reply", $"bk:v:{CallApp.Short(app)}", CallApp.Name(app));
                        plan.Say(TextKeys.UrfAnswerCorrected, Fill: new Dictionary<string, string> { ["changed"] = $"المكالمة تبقى {CallApp.Name(app)}" });
                    }
                    if (typedPress is null && bookingOn && TypedChoice.Times(waiting, raw, now) is { } asked)
                    {
                        var free = asked.Shown is null && asked.Exact && await FreeAtAsync(booking!, bookingSettings, settings, asked, now, ct);
                        typedPress = asked.Shown ?? (free ? TypedChoice.PickAt(asked.Times, asked.At) : TypedChoice.TimesFrom(asked.Times, asked.At));
                        // v1.67 (the owner: «الساعة 4» at 4:41 got the list with no word why): why the time he asked is not the one
                        // booked, in the owner's words, before the free times
                        var why = asked.Passed ? TextKeys.BookingTimePassed : asked.Shown is null && asked.Exact && !free ? TextKeys.BookingTimeTaken : null;
                        if (why is not null && texts.TryGetValue(why, out var whyText) && whyText.Active)
                        {
                            plan.Say(why, Fill: new Dictionary<string, string> { ["time"] = BookingWords.Time(asked.Asked ?? asked.At) });
                        }
                    }
                }

                if (typedPress is not null)
                {
                    turn = turn with { Messages = [turn.Messages[^1] with { Type = MessageType.Interactive, Text = null, Interactive = typedPress }] };
                    classification = typedReading; // kept in the log: what the AI read (null when the code read it)
                    typedReading = null;
                    flow = new Flow(turn, state, list, null, plan, settings.Flag(HandoffEnabledKey), bookingOn ? bookingSettings : null,
                        servicesOn, urfOn, urfOpen, ageRefusal: ageRefusal, urgentOn: urgentOn, situation: situation, understanding: understanding)
                    {
                        WordsRead = classification, // v1.85: the same reading, kept with the press (nothing when the code read them)
                        ClientWords = clientWords,
                    };
                }
            }

            // TASK 08: a button or a list row Hazem sent is read without the AI. TASK 12: a reminder's two buttons
            // whenever the reminders run (an appointment booked before the booking was switched off still gets them).
            var pressed = ChoiceIn(turn);
            var choice = pressed is { Kind: 'a' or 'e' }
                ? (remindersOn && flow.MayOrder ? pressed : null)
                : (bookingOn && flow.MayBook ? pressed : null);
            // TASK 11 (B-11): the answer to the Urfi question waiting: its button, or the typed ages (never the AI). Only words
            // with a number are read as the ages: «عايز أكلم موظف» or «بكام؟» go to the AI as any message.
            var urfButton = choice is null ? UrfAnswerIn(turn) : null;
            var urfAnswer = urfButton is not null && urfCase is { State: UrfCase.Collecting } && flow.MayBook ? urfButton : null;
            var agesTyped = choice is null && urfButton is null && urfCase is { State: UrfCase.Collecting, Step: UrfStep.Ages } && flow.MayBook
                            && FileIn(turn) is null && AiInput.Build(turn) is { } typed && (typed.Any(char.IsDigit) || understanding && NumberWords.Any(typed))
                ? typed
                : null;
            var agesDigits = agesTyped is null ? null : NumberWords.ToDigits(agesTyped);
            // v1.90 (Ahmed Amin's chat: «77و90» with «طب هو لازم يكون في شهود؟» in one turn: the ages were taken, the question thrown
            // away): with hazem.urf_case_said on, the code reads the ages alone only when the message IS the ages; any more words go
            // to the AI, which reads the ages in them as well (as v1.85 for typed words that pick a button)
            var agesWithMore = agesDigits is not null && understanding && plan.CaseSaidOn && UrfAges.Parse(agesDigits) is not null && !UrfAges.IsOnly(agesDigits);
            var urfAges = agesTyped is not null && !agesWithMore
                          // v1.84 (TASK 20): a QUESTION that is not the two ages («لو هي 17 سنة ينفع؟») is read by the AI, as any question
                          && !(understanding && plan.CaseSaidOn && UrfAges.Parse(agesDigits) is null && agesTyped.TrimEnd() is [.., '؟' or '?']);
            // TASK 09 / 10 (B-05, B-16, T-09): a file from the client never reaches the AI, nor any word sent with it:
            // a receipt (an image) for what waits for one, the documents of a service order, or «send an image».
            ReceiptOutcome? receipt = null;
            AddFileOutcome? documents = null;
            AddFileOutcome? urfDocuments = null;
            var askImage = false;
            ServiceKind? papersFor = null;
            if (choice is null && urfButton is null && !urfAges && (bookingOn || servicesOn) && flow.MayOrder && services is not null
                && FileIn(turn) is { } m)
            {
                var image = m.Type == MessageType.Image;
                var target = await services.FileTargetAsync(state.Person.Id, image, ct);
                // v1.72: an image while a payment waits is its receipt, unless his words with it say it is something else («دي
                // البطاقة مش التحويل»): the AI reads those words (never the image), and the file then goes where a file that is
                // not a receipt goes (the case's documents, or «ابعت صورة التحويل»). No words, or words that do not say: as before.
                if (understanding && image && target.Target is FileTarget.Hold or FileTarget.BookingPayment or FileTarget.LateHold or FileTarget.OrderPayment
                    && AiInput.Build(turn) is { } withFile && withFile.Any(char.IsLetter))
                {
                    classification = Classification.From(await classifier.ClassifyAsync("[مرفق صورة]\n" + withFile, settings, ct), settings);
                    if (classification.Call?.Answer?.FileIs == "other")
                    {
                        target = await services.FileTargetAsync(state.Person.Id, false, ct);
                    }
                }

                switch (target.Target)
                {
                    case FileTarget.OrderPayment when servicesOn && booking is not null:
                    case FileTarget.Hold or FileTarget.BookingPayment or FileTarget.LateHold when bookingOn:
                        receipt = await booking!.ReceiptAsync(bookingSettings, settings,
                            new ReceiptRequest(state.Person.Id, m.Wamid, m.Media!.Bucket!, m.Media.Key!, m.Media.Sha256!, m.Media.MimeType), now, ct,
                            urgentCall: urgentOn);
                        break;
                    case FileTarget.OrderDocuments when servicesOn:
                        documents = await services.AddFilesAsync(state.Person.Id, StoredFiles(turn), ct);
                        break;
                    case FileTarget.UrfDocuments when urfOn:
                        urfDocuments = await urf!.AddFilesAsync(state.Person.Id, StoredFiles(turn), ct);
                        break;
                    case FileTarget.AskImage:
                        askImage = true; // P7: a PDF or Word is no receipt
                        break;
                    case FileTarget.None when servicesOn && PapersAskedFor(situation) is { } asked:
                        papersFor = asked; // v1.43: his papers right after a written service's text start its order
                        break;
                }
            }
            else if (choice is null && urfButton is null && !urfAges && (bookingOn || servicesOn) && flow.MayOrder && services is not null
                     && turn.Messages.Any(x => x.Type == MessageType.Video))
            {
                // v1.70 (Nehad's chat: a video while his time waited for the receipt got «استلمت الفيديو ✅»): a video is no
                // receipt either. While a payment waits for its image he is asked for the screenshot (P7's approved text).
                var target = await services.FileTargetAsync(state.Person.Id, true, ct);
                askImage = target.Target is FileTarget.Hold or FileTarget.BookingPayment or FileTarget.LateHold or FileTarget.OrderPayment;
            }

            // v1.30 (B-01.3): a row of the services list, read without the AI: the service's own flow (or «احكي مشكلتي»).
            var servicePress = choice is null && urfButton is null && !urfAges && receipt is null && !askImage && documents is null
                               && urfDocuments is null && papersFor is null && flow.MayOrder ? ServiceRow.In(turn) : null;
            if (servicePress is { } row)
            {
                if (row.IsTell)
                {
                    plan.Say(TextKeys.ServicesTell);
                }
                else if (row.IsMenu)
                {
                    flow.ShowServices(); // v1.32: the welcome's «خدمات المكتب»
                }
                else if (row.IsClient)
                {
                    // v1.122 (Ahmed Amin's test on the server: «كنت عايز اعرف تفاصيل قضيتي» under the welcome was read as
                    // «📁 أنا موكل حالي», B-32, and went to the office): his words picking that button, or the button on a first
                    // contact, ask the case question as the button itself does; Watheq not ready, or the question off: v1.116.
                    if (caseOn && await caseStatus!.StartAsync(turn.WaId, texts, settings, now, ct) is { Unavailable: false } asked)
                    {
                        plan.Steps.AddRange(asked.Steps);
                        caseNotes.Add(asked.Note);
                    }
                    else
                    {
                        flow.FollowMatter(); // v1.116: «📁 أنا موكل حالي»
                    }
                }
                else
                {
                    // v1.91 (Ahmed Amin's chat: «عايز اتجوز عرفي» under the services list took its row «جواز أو طلاق عرفي» and got
                    // «تحت أمرك، قولّي المطلوب»): words that pick a row are read as the AI read them when it knew more than the row
                    // says (a marriage, not «marriage or divorce»). Switch off: as v1.81.
                    var asRow = row.AsClassification;
                    if (plan.CaseSaidOn && asRow is { Service: Service.UrfUnclear }
                        && flow.WordsRead is { Service: Service.UrfMarriage or Service.UrfDivorce } read)
                    {
                        asRow = asRow with { Service = read.Service };
                    }

                    flow = new Flow(turn, state, list, asRow, plan, settings.Flag(HandoffEnabledKey),
                        bookingOn ? bookingSettings : null, servicesOn, urfOn, urfOpen, null, ageRefusal, returning, urgentOn, situation, understanding);
                    flow.Respond(firstContact);
                }
            }
            else if (choice is not null)
            {
                // v1.22 (B-25): words typed with the press («أخويا عنده قضية قتل» + a time): the AI reads their topic only,
                // for the booking and the lawyer's calendar; the press is still answered by code, never by the AI.
                if (AiInput.Build(turn with { Messages = [.. turn.Messages.Where(m => m.Interactive is null && m.Button is null)] })
                    is { } withPress && withPress.Any(char.IsLetter)) // the press's own title is no words of the client
                {
                    classification = Classification.From(await classifier.ClassifyAsync(withPress, settings, ct), settings);
                    flow.NoteTopic(classification);
                }

                flow.RespondToChoice(choice);
            }
            else if (urfAnswer is not null || urfAges)
            {
                flow.RespondToUrf(urfAnswer);
            }
            else if (urfButton is not null)
            {
                flow.RespondToOldUrfButton(urfButton); // a button from a question no longer waiting: his answer to it (v1.79), never to the AI
            }
            else if (urfDocuments is { Status: not AddFileStatus.None })
            {
                flow.RespondToUrfDocuments(urfDocuments);
            }
            else if (receipt is not null || askImage)
            {
                flow.RespondToReceipt(receipt);
            }
            else if (documents is { Status: not AddFileStatus.None })
            {
                flow.RespondToDocuments(documents);
            }
            else if (papersFor is { } started)
            {
                flow.RespondToPapers(started);
            }
            else
            {
                var aiText = AiInput.Build(turn);
                // v1.21 (B-01.6): the greeting answered in kind (by code). A goodbye alone, past the first message, is
                // answered alone: no AI, nothing else. The first message still gets the welcome and the name (B-01.1).
                var courtesy = Courtesy.Read(aiText);
                var greet = courtesy.TextKey is { } gk && texts.TryGetValue(gk, out var gt) && gt.Active ? gk : null;
                if (greet is not null && courtesy.EndsTheChat && !firstContact)
                {
                    plan.Say(greet);
                }
                else
                {
                    if (typedReading is not null)
                    {
                        classification = typedReading; // v1.47 (B-32): read once, with the choices waiting
                    }
                    else if (aiText is not null)
                    {
                        // 0032: the AI down → an insult or a plain thanks is still read by code (Backstop)
                        // v1.41 (TASK 17, part B): the AI reads the message with what a person would know before it
                        var (understood, his) = chat is null || firstContact ? (aiText, [aiText]) : await WithContextAsync(turn, aiText, situation, settings, ct);
                        clientWords = his;
                        classification = Backstop.Apply(
                            Classification.From(await classifier.ClassifyAsync(understood, settings, ct), settings), aiText);
                    }

                    IReadOnlyList<InfoTopic> also = understanding ? UnderstandingV2.AlsoAsked(classification?.Call?.Answer, classification?.Topic) : [];
                    var office = classification is { Intent: Intent.OfficeInfo } || also.Count > 0
                        ? await OfficeDetailsAsync(settings, classification?.Topic == InfoTopic.Hours || also.Contains(InfoTopic.Hours), now, ct)
                        : null;
                    flow = new Flow(turn, state, list, classification, plan, settings.Flag(HandoffEnabledKey), bookingOn ? bookingSettings : null,
                        servicesOn, urfOn, urfOpen, office, ageRefusal, returning, urgentOn, situation, understanding)
                    {
                        ClientWords = clientWords,
                    };
                    freeText = aiText is not null;
                    // v1.32: the list did not know the greeting («صباحين الخير»): the kind the AI read, answered the same way
                    if (greet is null && classification is { IsFallback: false, Courtesy: not CourtesyKind.None } read
                        && new CourtesyMatch(read.Courtesy, false).TextKey is { } ak && texts.TryGetValue(ak, out var at) && at.Active)
                    {
                        greet = ak;
                    }

                    if (greet is not null && classification?.Intent != Intent.Abusive)
                    {
                        plan.Say(greet); // first, so it opens Hazem's answer
                    }

                    if (classification?.Call?.Answer is { CaseField: { } readField } aiRead)
                    {
                        // v1.122 (the owner, 2026-12-17): what the AI read of his question about his case, so a wrong answer can be traced
                        caseNotes.Add($"ai read {readField}" + (aiRead.HearingPicks is { Count: > 0 } p ? $" [{string.Join(", ", p)}]" : ""));
                    }

                    if (agesWithMore && classification is null or { IsFallback: true })
                    {
                        flow.RespondToUrf(null); // v1.90: the AI could not read them: the ages the code found, as before
                    }
                    else if (caseOn && classification is { Intent: Intent.ExistingMatter, IsFallback: false }
                             && classification.Call?.Answer is { } heard
                             && CaseFields.From(heard.CaseField) is (CaseField.OneHearing or CaseField.AllHearings) and var which
                             && await caseStatus!.HearingAsync(turn.WaId, which, AiInput.Build(turn), heard.HearingPicks, texts,
                                 now, ct) is { } hearing)
                    {
                        // v1.122 (the owner: «حصل ايه في جلسة 12/12؟»): the hearing he names, or them all, from his cases just told.
                        // Not found (or found twice), no hearings from Watheq, or asked again: on as before (his case first, else the office)
                        plan.Steps.AddRange(hearing.Steps);
                        caseNotes.Add(hearing.Note);
                    }
                    else if (caseOn && classification is { Intent: Intent.ExistingMatter, IsFallback: false }
                             && CaseFields.From(classification.Call?.Answer?.CaseField) is { } field
                             && await caseStatus!.FieldAsync(turn.WaId, field, texts, settings, now, ct) is { } item)
                    {
                        // v1.122: his case just told, he asks one item of it («الجلسة الجاية امتى»): its lines, not the office
                        plan.Steps.AddRange(item.Steps);
                        caseNotes.Add(item.Note);
                    }
                    else if (caseOn && classification is { Intent: Intent.ExistingMatter, IsFallback: false }
                             && !await caseStatus!.ToldLatelyAsync(turn.WaId, now, ct) // v1.122: told once, then the usual way
                             && await caseStatus!.StartAsync(turn.WaId, texts, settings, now, ct, FirstAsk(classification, turn)) is { Unavailable: false } asked)
                    {
                        // v1.121 (B-04.1): «قضيتي وصلت لإيه»: his cases from Watheq once he proves who he is; Watheq not answering
                        // → B-04 as before (the office)
                        plan.Steps.AddRange(asked.Steps);
                        caseNotes.Add(asked.Note);
                    }
                    else
                    {
                        flow.Respond(firstContact);
                    }
                }
            }

            if (freeText)
            {
                flow.KeepTheStep(); // v1.47 (B-32): never back to the offer while a later booking step waits
            }

            if (flow.HasBookingWork)
            {
                await flow.RunBookingAsync(booking!, settings, ct);
            }

            flow.WordsGoWithTheTurn(); // v1.112: after the turn's own work, so they go with its task when it has one

            if (flow.ServiceToOpen is { } kind)
            {
                await services!.OpenAsync(state.Person.Id, flow.State.Intake.Id, kind, turn.TurnId, ct);
                if (flow.FilesToOrder)
                {
                    await services.AddFilesAsync(state.Person.Id, StoredFiles(turn), ct);
                }
            }

            if (flow.UrfChanged && flow.Urf is { } changed)
            {
                urfToSave = changed;
            }

            if (freeText && !flow.AskedStatus)
            {
                NotTwiceInARow(plan, situation, texts, classification is { Intent: Intent.ConsultationRequest },
                    writes: writer is not null && chat is not null && settings.Flag(Conversational.SwitchKey));
            }

            state = flow.State;
        }
        else if (state.Conversation.State == ConversationState.HumanHandoff && state.Conversation.LastStaffMessageAt is null
                 && history is not null && texts.TryGetValue(TextKeys.HandoffWaiting, out var waitingText) && waitingText.Active
                 && !(await history.SituationAsync(state.Person.Id, turn.WaId, now, ct)).LastReplyKeys.Contains(TextKeys.HandoffWaiting))
        {
            // v1.48 (B-12): he asked for someone and nobody from the office has answered yet (04:00 at night): his first message
            // after it hears that it arrived, once; Hazem is silent again after it, and always once a staff member writes.
            plan.Say(TextKeys.HandoffWaiting);
        }

        OfficeAnswersWhen(plan, texts); // v1.115: outside the office's hours, when the office answers him

        // v1.117 (the owner: «ولما يرجع لحازم برضو نفس الكلام»): back with Hazem 12 hours after the staff's last message, the client
        // hears who is with him again, after the greeting in kind and before the answer. Put in once the turn is decided, so no
        // step of the flow takes it for an answer already given. As approved, word for word; off in «النصوص», nothing.
        if (backFromStaff)
        {
            plan.Steps.Insert(plan.Steps.TakeWhile(s => IsGreeting(s.Key)).Count(), new ReplyStep(TextKeys.HazemBack));
        }

        var composed = ReplyComposer.Compose(turn.TurnId, turn.Messages[^1].Wamid, plan.Steps, texts);

        // v1.58: every AI call of this turn, for what the conversation cost (the classifier, the writer, its retry, the reviewer)
        var usage = new List<Costs.AiUsage>();
        if (classification?.Call is { Tokens: { } classified } call)
        {
            usage.Add(new Costs.AiUsage(Costs.AiUsageKind.Classify, call.Model, classified, call.LatencyMs));
        }

        usage.AddRange(caseUsage); // v1.121: the «أخرى» decision said in plain words

        // v1.41 (TASK 17): the everyday reply in the writer's words, checked by code; off, down or doubtful → as approved.
        WrittenReply? written = null;
        string? repeatNote = null;
        if (writer is not null && chat is not null && settings.Flag(Conversational.SwitchKey) && composed.Actions.Count > 0)
        {
            // v1.45 (TASK 18 §3.2): «حقايق المكتب» with the panel's prices; the writer answers his question from them
            var prices = Prices.PriceList.From(settings);
            var facts = string.Join("\n", Conversational.FactKeys.Select(k => texts.TryGetValue(k, out var t) && t.Active ? prices.Fill(t.Text) : null)
                .Where(t => t is not null)
                .Append(settings.Get(OfficeInfo.AddressKey) is { Length: > 0 } address ? $"عنوان المكتب: {address}." : null)
                // v1.53 (phase 3): «دليل التعامل», the owner's rules for each kind of moment, edited in «النصوص»
                .Append(settings.Flag(UnderstandingV2.SwitchKey) && Playbook(texts) is { Length: > 0 } playbook
                    ? "دليل التعامل:\n" + prices.Fill(playbook)
                    : null)
                .Append(pastWords is null ? null : "عن العميل (متتكلمش عنه غير لو سأل عن ميعاده): " + pastWords + ".") // v1.91: never «قبل الميعاد» once it passed; v1.92: only when he asks
                .Where(t => t is not null));
            var rewritten = await Conversational.RewriteAsync(composed, writer, chat, turn, Salutation.Call(state.Person), settings, ct,
                facts, state.Person.NameGender, reviewer, lastReplyKeys, repeated: plan.Repeated);
            (composed, written) = (rewritten.Composed, rewritten.Written);
            if (rewritten.Usage is { } writing)
            {
                usage.AddRange(writing);
            }

            // v1.111: the same answer again could not be said in new words (refused, down, or nothing written): never the same
            // words: «معلش لو مش واضح…» with the services and a person (v1.39), itself in the writer's words when it can
            if (plan.Repeated && written is not { Guard: WrittenReply.Passed } && RepeatChoice(plan, texts))
            {
                repeatNote = $"repeat not written anew ({written?.Guard ?? "nothing written"}): repeat_choice";
                var choice = await Conversational.RewriteAsync(ReplyComposer.Compose(turn.TurnId, turn.Messages[^1].Wamid, plan.Steps, texts),
                    writer, chat, turn, Salutation.Call(state.Person), settings, ct, facts, state.Person.NameGender, reviewer, lastReplyKeys);
                (composed, written) = (choice.Composed, choice.Written ?? written);
                if (choice.Usage is { } again)
                {
                    usage.AddRange(again);
                }
            }

            if (written is { Guard: WrittenReply.Passed, FromFacts: true }) // set only when the message held service_detail
            {
                // v1.48: his question was answered from «حقايق المكتب»: the office has nothing to answer, so no task for it
                plan.Tasks.RemoveAll(t => t.Kind == PendingTask.ServiceQuestion);
            }
        }

        // Keys and reasons only (never a text): the API logs them with the turn.
        var notes = composed.Skipped.Select(x => $"text {x.Key} not sent: {x.Reason}").ToList();
        notes.AddRange(caseNotes);
        if (written is { } w)
        {
            notes.Add($"written {w.Purpose}: {w.Guard}");
        }
        if (repeatNote is not null)
        {
            notes.Add(repeatNote);
        }
        if (classification is { IsFallback: true })
        {
            notes.Add($"classification fell back to other: {classification.FallbackReason}");
        }
        else if (classification?.BackstopFor is { } failed)
        {
            notes.Add($"classification {failed}: read by code as {Classification.Code(classification.Intent)}");
        }

        var effects = new TurnEffects(state, plan.Tasks,
            classification is null ? null : ClassificationRecord.From(turn.TurnId, classification), composed.Records, written, urfToSave, usage);
        return new TurnDecision(ResponderName, composed.Actions, effects, notes);
    }

    /// <summary>
    /// v1.121 (B-04.1): a turn the case question answers by code. His answer to the question waiting; or «📁 أنا موكل حالي» (which
    /// with the case question on asks him to prove who he is first, then tells him his cases). False: the turn goes on as any other
    /// (no question waiting, words that are no answer to it, or Watheq not answering when he pressed the button: B-04 as before).
    /// </summary>
    private async Task<bool> CaseTurnAsync(Turn turn, ListMatch list, HazemSettings settings, IReadOnlyDictionary<string, ApprovedText> texts,
        Plan plan, DateTimeOffset now, List<Costs.AiUsage> usage, List<string> notes, CancellationToken ct)
    {
        var outcome = await caseStatus!.ContinueAsync(turn, texts, settings, now, ct);
        if (outcome is null && ServiceRow.In(turn) is { IsClient: true })
        {
            outcome = await caseStatus.StartAsync(turn.WaId, texts, settings, now, ct);
            if (outcome.Unavailable)
            {
                notes.Add(outcome.Note);
                return false; // «📁 أنا موكل حالي» as v1.116: the office at once
            }
        }

        if (outcome is null)
        {
            return false;
        }

        notes.Add(outcome.Note);
        usage.AddRange(outcome.Usage ?? []);
        if (outcome.Unavailable || outcome.ToOffice)
        {
            // he answered, and Watheq could not (or he picked no case after being asked again): B-04, his message reaches the office
            // (his staff member's when listed)
            plan.Say(TextKeys.ExistingMatter);
            plan.Task(PendingTask.ExistingClientMessage, list.ExistingClient?.StaffId);
            return true;
        }

        plan.Steps.AddRange(outcome.Steps);
        return true;
    }

    /// <summary>
    /// v1.41 (TASK 17, part B): the message as the classifier reads it: Hazem's last message, the client's message before
    /// this one, and what he has open, before it (AiContext). Nothing before it on a first contact.
    /// </summary>
    /// <returns>The AI's input, and (v1.87) the client's own words in it: this message and his messages before it.</returns>
    private async Task<(string Text, IReadOnlyList<string> His)> WithContextAsync(Turn turn, string message, ClientSituation situation,
        HazemSettings settings, CancellationToken ct)
    {
        var understanding = settings.Flag(UnderstandingV2.SwitchKey);
        var lines = await chat!.RecentAsync(turn.WaId, understanding ? UnderstandingV2.HistoryTurns : 2, ct);
        var open = situation.Kind switch
        {
            SituationKind.UrgentWaiting => "استشارة عاجلة مدفوعة مستنية مكالمة المستشار",
            SituationKind.HeldUnpaid => "ميعاد ممسوك مستني صورة التحويل",
            SituationKind.Confirmed => "ميعاد متأكد لسه جاي",
            SituationKind.Order => "طلب خدمة مكتوبة شغال",
            _ => "مفيش حاجة مفتوحة",
        };
        if (PastSaid(situation, settings) is { } past)
        {
            open += "؛ " + past; // v1.91: the appointment that passed, so «كان امتي؟» and «ميعاد تاني» are read with it
        }


        // v1.47 (B-32): the choices still waiting, for the one his words pick (and now, for a day or a time he asks for)
        var waiting = situation.Facts.Waiting is { Count: > 0 } w ? TypedChoice.Titles(w) : null;
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), OfficeHours.Cairo);
        var today = waiting is null ? null
            : $"{BookingWords.DayName(local.DayOfWeek)} {local.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}";
        // v1.52: the turns before the last two, oldest first, for what he wants now
        var earlier = understanding && lines.Count > 2
            ? lines.Take(lines.Count - 2).Select(l => (l.FromClient ? "العميل: " : "حازم: ") + l.Text).ToList()
            : null;
        return (AiContext.Build(message, lines.LastOrDefault(l => !l.FromClient)?.Text, lines.LastOrDefault(l => l.FromClient)?.Text, open,
            waiting, today, earlier), [message, .. lines.Where(l => l.FromClient).Select(l => l.Text)]);
    }

    /// <summary>
    /// v1.91: his last appointment that has passed, in words, with the switch on (understanding v2 and hazem.urf_case_said);
    /// null otherwise. Off: as v1.81.
    /// </summary>
    private string? PastSaid(ClientSituation situation, HazemSettings settings, bool toHim = false) =>
        settings.Flag(UnderstandingV2.SwitchKey) && settings.Flag(UrfCaseSaid.SwitchKey) && situation.Facts.Last is { } last
            ? last.Words(clock.GetUtcNow(), toHim)
            : null;

    /// <summary>v1.53 (phase 3): «دليل التعامل», its approved parts in order (never sent).</summary>
    private static string Playbook(IReadOnlyDictionary<string, ApprovedText> texts) => string.Join("\n",
        texts.Where(kv => kv.Key.StartsWith(TextKeys.OfficePlaybook, StringComparison.Ordinal) && kv.Value.Active)
            .OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value.Text)); // office_playbook, …_more, …_more2

    /// <summary>v1.47 (B-32): the exact time he typed is free to book (moving an appointment always goes through its list).</summary>
    private static async Task<bool> FreeAtAsync(BookingDesk desk, BookingSettings b, HazemSettings settings, TimesAsked asked,
        DateTimeOffset now, CancellationToken ct)
    {
        if (asked.Times.Service is not { } service || asked.Times.AppointmentId is not null)
        {
            return false;
        }

        var found = await desk.FindAsync(b, settings, service, now, asked.At.AddTicks(-1), BookingDesk.Today(asked.At), 1, null, ct);
        return found.CalendarAvailable && found.Slots is [var first] && first.Start == asked.At;
    }

    /// <summary>v1.43: the written service whose text (asking for the papers) the client got last, if any.</summary>
    private static ServiceKind? PapersAskedFor(ClientSituation situation) =>
        situation.RepliedLast(TextKeys.DocumentReviewRequest) ? ServiceKind.DocumentReview
        : situation.RepliedLast(TextKeys.ContractDraftingRequest) ? ServiceKind.ContractDrafting
        : situation.RepliedLast(TextKeys.FormalNoticeRequest) ? ServiceKind.FormalNotice
        : null;

    /// <summary>B-13: an ad (Meta referral), a wa.me link code, or direct. First contact only.</summary>
    private static void RecordSource(Person person, Turn turn, HazemSettings settings, DateTimeOffset now)
    {
        if (person.FirstSeenAt is not null)
        {
            return;
        }

        if (turn.Messages.FirstOrDefault(m => m.Referral is not null)?.Referral is { } r)
        {
            person.FirstSeen("ad", System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, string?> { ["source_type"] = r.SourceType, ["source_id"] = r.SourceId, ["headline"] = r.Headline }), now);
            return;
        }

        var firstText = turn.Messages.FirstOrDefault(m => m.Type == MessageType.Text)?.Text ?? "";
        var code = settings.List(LinkCodesKey).FirstOrDefault(c => firstText.Contains(c, StringComparison.OrdinalIgnoreCase));
        if (code is not null)
        {
            person.FirstSeen("link", System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["code"] = code }), now);
            return;
        }

        person.FirstSeen("direct", null, now);
    }

    /// <summary>
    /// v1.31 (B-26): the rating's row the client pressed (a list row inside the 24 hours, the template's quick reply outside),
    /// read by code: the first answer is stored and answered; «يحتاج للتحسين» is a task for the managers; a second press of
    /// an answered rating gets the same kind of reply and changes nothing; somebody else's id gets nothing. Words without a
    /// press: the reason after «يحتاج للتحسين» when they are the client's next message within 24 hours (no reply: the
    /// office calls, as rating_low told him). True when the turn was one of these.
    /// </summary>
    private async Task<bool> RatingTurnAsync(Turn turn, ClientState state, Plan plan, DateTimeOffset now, CancellationToken ct)
    {
        var last = turn.Messages.LastOrDefault(m => m.Interactive?.Id is not null || m.Button?.Payload is not null);
        if (RatingButtons.Parse(last?.Interactive?.Id ?? last?.Button?.Payload) is { } press)
        {
            var answer = await ratings!.AnswerAsync(state.Person.Id, press, turn.TurnId, now, ct);
            switch (answer.Status)
            {
                case RatingAnswerStatus.Recorded:
                    plan.Say(RatingTexts.Reply(press.Score));
                    if (press.IsLow)
                    {
                        plan.Task(PendingTask.RatingLow);
                    }

                    break;
                case RatingAnswerStatus.Again:
                    plan.Say(answer.Score is null ? TextKeys.RatingLater : TextKeys.RatingThanks);
                    break;
            }

            return true;
        }

        return last is null && !turn.Messages.Any(IsStoredFile) && AiInput.Build(turn) is { } words && words.Any(char.IsLetter)
               && await ratings!.TakeReasonAsync(state.Person.Id, turn.WaId, turn.TurnId, now, ct);
    }

    /// <summary>
    /// v1.31 (B-01.7, S-02): a new client (never a listed one, the lawyer's list or a colleague) whose name is settled and whose
    /// open request is finished (<see cref="ReturningClient.Finished"/>): that intake is closed and a new one opens for the
    /// same person, classified at once. Null when the request goes on.
    /// </summary>
    private async Task<ClientState?> FreshIntakeAsync(Turn turn, ClientState state, ListMatch list, HazemSettings settings, DateTimeOffset now,
        CancellationToken ct)
    {
        var open = state.Intake;
        if (list.ExistingClient is not null || list.LawyerDirect || !open.IsClassified
            || open.ClientType != ClientType.NewClient
            || !ReturningClient.Finished(await history!.FactsAsync(state.Person.Id, turn.WaId, open.Id, ct), now, ReturningClient.Quiet(settings)))
        {
            return null;
        }

        Check(open.MoveTo(IntakeState.Closed));
        var fresh = Intake.Open(state.Person);
        Check(fresh.Classify(ClientType.NewClient));
        state.ClosedIntakes.Add(open);
        return state with { Intake = fresh };
    }

    /// <summary>The booking id of the last button or list row the client pressed, if any.</summary>
    private static BookingChoice? ChoiceIn(Turn turn)
    {
        var last = turn.Messages.LastOrDefault(m => m.Interactive?.Id is not null || m.Button?.Payload is not null);
        var choice = BookingChoice.Parse(last?.Interactive?.Id ?? last?.Button?.Payload);
        // v1.22: «🏢 مقابلة في المكتب» and then, in the same turn, a time from the phone list: the client changed his mind
        // on the way; the kind he pressed wins and its own times are offered, rather than holding the other kind.
        if (choice is { Kind: 's' })
        {
            var mode = turn.Messages.Select(m => BookingChoice.Parse(m.Interactive?.Id ?? m.Button?.Payload))
                .LastOrDefault(p => p is { Kind: 'm' });
            if (mode is not null && mode.Service != choice.Service)
            {
                return mode;
            }
        }

        return choice;
    }

    /// <summary>
    /// TASK 06 (B-20): what an office answer is filled with, from «بيانات المكتب» and (for the hours) the panel's default week.
    /// A detail not written yet is left out, so its answer is not sent half.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> OfficeDetailsAsync(HazemSettings settings, bool hours, DateTimeOffset now,
        CancellationToken ct)
    {
        var o = OfficeInfo.From(settings);
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string slot, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                details[slot] = value;
            }
        }

        Add("address", o.Address);
        Add("map", o.MapUrl);
        Add("instapay", o.InstaPay);
        Add("wallet", o.WalletNumber.Length > 0 ? o.Wallet : null);
        if (hours && booking is not null)
        {
            Add("hours", await booking.WeekHoursAsync(now, ct, BookingSettings.OfficeWindowFrom(settings))); // v1.113: the office's too
        }

        return details;
    }

    /// <summary>TASK 11: the Urfi button the client pressed last, if any.</summary>
    private static UrfAnswer? UrfAnswerIn(Turn turn)
    {
        var last = turn.Messages.LastOrDefault(m => m.Interactive?.Id is not null || m.Button?.Payload is not null);
        return UrfAnswer.Parse(last?.Interactive?.Id ?? last?.Button?.Payload);
    }

    /// <summary>
    /// B-05 (P7), B-16: the last stored image or document with its place in storage. An image may be a
    /// receipt; a PDF or Word goes to a service order waiting for documents, or Hazem asks for an image.
    /// </summary>
    /// <summary>v1.81: WhatsApp's album wrapper (photos sent at once), as wa_message_json gives it (migration 0065).</summary>
    public static bool IsAlbumWrapper(IncomingMessage m) =>
        m.Type == MessageType.Unsupported && string.Equals(m.OriginalType, "album", StringComparison.Ordinal);

    private static IncomingMessage? FileIn(Turn turn) => turn.Messages.LastOrDefault(m =>
        IsStoredFile(m) && (m.Type != MessageType.Image || m.Media!.Sha256 is not null)); // a receipt needs its sha256 (duplicates)

    /// <summary>B-16.2: every stored image and document of the turn (a contract comes in several pages).</summary>
    private static IEnumerable<StoredFile> StoredFiles(Turn turn) => turn.Messages.Where(IsStoredFile)
        .Select(m => new StoredFile(m.Wamid, m.Media!.Bucket!, m.Media.Key!, m.Media.MimeType, m.Media.Filename));

    private static bool IsStoredFile(IncomingMessage m) =>
        m.Type is MessageType.Image or MessageType.Document
        && m.Media is { Status: MediaStatus.Stored, Bucket: not null, Key: not null };

    /// <summary>A refused transition here is a bug in the flow, not a client's mistake.</summary>
    private static void Check(Result r)
    {
        if (!r.IsOk)
        {
            throw new InvalidOperationException($"{r.Error!.Code}: {r.Error.Message}");
        }
    }

    /// <summary>The decisions for one turn. Changes the state in memory; the store saves it with the turn.</summary>
    private sealed class Flow(Turn turn, ClientState state, ListMatch list, Classification? c, Plan plan, bool handoffEnabled,
        BookingSettings? booking, bool servicesOn, bool urfOn = false, IReadOnlyList<UrfCase>? urfOpen = null,
        IReadOnlyDictionary<string, string>? office = null, AgeRefusal? ageRefusal = null, bool returning = false, bool urgentOn = false,
        ClientSituation? situation = null, bool understanding = false)
    {
        /// <summary>v1.39 (TASK 16): what the client has with the office before this turn.</summary>
        private readonly ClientSituation situation = situation ?? ClientSituation.None;

        /// <summary>v1.52 (phase 1): he only asks, does not want it, or finds it too dear: nothing is pushed at him this turn.</summary>
        private bool paused;

        /// <summary>v1.39: the client asked for his situation («فاكرني؟»، or «مستعجل» while his paid call waits): no forbidden rule 2 on it.</summary>
        public bool AskedStatus { get; private set; }

        /// <summary>v1.39 (3.6): {{call}}, how Hazem calls him in the texts that have it.</summary>
        private Dictionary<string, string> CallFill() => new() { ["call"] = Salutation.Call(State.Person) };

        /// <summary>TASK 11: the client's Urfi case (B-11) this turn is about (the newest running one), as the turn leaves it.</summary>
        public UrfCase? Urf { get; private set; } = urfOpen?.FirstOrDefault();

        /// <summary>The case changed in this turn and must be saved.</summary>
        public bool UrfChanged { get; private set; }

        /// <summary>v1.75: an answer given before was corrected this turn (said back first): its question is asked plainly, never «علشان نكمّل».</summary>
        private bool urfCorrected;

        /// <summary>v1.119: the paper of the wife's past (<see cref="UrfCase.Paper"/>) as the case was when the turn began.</summary>
        private readonly string? urfPaperBefore = UrfCase.Paper(urfOpen?.FirstOrDefault()?.WifePast);

        /// <summary>v1.119: urf_bring_paper was said in this reply.</summary>
        private bool urfPaperSaid;

        /// <summary>TASK 10: the written service to open an order for (B-16.1), once the flow is done.</summary>
        public ServiceKind? ServiceToOpen { get; private set; }

        /// <summary>The turn's documents go to that order once it is open (they came with the request).</summary>
        public bool FilesToOrder { get; private set; }

        public ClientState State { get; private set; } = state;

        private Intake Intake => State.Intake;

        /// <summary>TASK 08: what is left to do with the booking (it needs the calendar and the database).</summary>
        private BookingWork? work;

        /// <summary>The classification being answered (the turn's, or the request kept from before the name).</summary>
        private Classification? answering;

        /// <summary>
        /// v1.85 (Ahmed Amin's chat: «اول جوازه وهجيب معاها اخوها والشهود هيبقوا صحابي» under «أول جوازة / اتطلقت / أرملة» was
        /// taken as the press «أول جوازة» only, then the guardian and the witnesses were asked again): typed words that pick one of
        /// the choices waiting are answered as that press, and what the AI read in the SAME words (the rest of his Urfi case) is
        /// kept with it. Null when the press was a real button, or the code read the words alone.
        /// </summary>
        public Classification? WordsRead { get; set; }

        /// <summary>
        /// v1.87 (the owner: the AI may change an answer he did not speak of): the client's own messages, this one and the ones before
        /// it that the AI read, so a change it reads is kept only when its words are his (<see cref="UrfFacts.Quoted"/>).
        /// </summary>
        public IReadOnlyList<string>? ClientWords { get; set; }

        public bool HasBookingWork => work is not null;

        /// <summary>v1.22: the Urfi case has its price and its times sent, and the client has not picked one yet.</summary>
        private bool UrfWaitsForTime => Urf is { State: UrfCase.DocumentsPending, AppointmentId: null };

        /// <summary>v1.22 (B-25): the topic of words typed together with a press, recorded for the booking.</summary>
        public void NoteTopic(Classification typed) =>
            Intake.RecordMatter(typed.Matter is { } m ? Classification.Code(m) : null,
                typed.Subtype is { } st ? Classification.Code(st) : null);

        /// <summary>
        /// A new or current client past the first message (v1.32: the name is no longer needed first); never the lists'
        /// lawyer or the roles (B-14).
        /// </summary>
        public bool MayOrder =>
            !list.LawyerDirect
            && Intake.State is not (IntakeState.New or IntakeState.AwaitingName)
            && Intake.ClientType is not (ClientType.Colleague or ClientType.Press or ClientType.Vendor or ClientType.LawyerDirect);

        public bool MayBook => booking is not null && MayOrder;

        /// <summary>
        /// The client pressed one of Hazem's buttons or list rows (no AI). Words typed or said in the same
        /// turn are not lost: the office gets a task with them (the panel shows the turn's words).
        /// </summary>
        public void RespondToChoice(BookingChoice choice)
        {
            WordsToOffice();
            work = choice.Kind switch
            {
                'm' when choice.Service == BookingService.PhoneVideo => new AskCallApp(), // 1.25 (B-23): where the lawyer calls
                'm' => new OfferTimes(choice.Service!, null, TextKeys.BookingChooseSlot, null),
                'v' => new OfferTimes(BookingService.PhoneVideo, null, TextKeys.BookingChooseSlot, null, App: choice.App),
                's' when !State.Person.NameSettled => AskNameFor(BookingChoice.Pick(choice.Service!, choice.At!.Value, choice.App)),
                's' => ContinuePick(BookingChoice.Pick(choice.Service!, choice.At!.Value, choice.App)), // v1.37: the number first, if needed
                'n' => new OfferTimes(choice.Service!, choice.At, TextKeys.BookingChooseSlot, null, App: choice.App),
                'r' => new StartChange(choice.AppointmentId!.Value),
                't' => new ChangeTo(choice.AppointmentId!.Value, choice.At!.Value),
                'u' => new MoreChanges(choice.AppointmentId!.Value, choice.At!.Value),
                'c' => new CancelIt(choice.AppointmentId!.Value),
                'a' => new AttendIt(choice.AppointmentId!.Value, choice.At!.Value),
                'e' => new ReminderChange(choice.AppointmentId!.Value),
                _ => new RefundIt(choice.AppointmentId!.Value),
            };
        }

        /// <summary>v1.35 (B-09): what waits for the name on the urgent path (not a time: the first free moment once it comes).</summary>
        private const string UrgentPick = "urgent";

        /// <summary>
        /// v1.90 (the same gap as the Urfi questions: his question is not a wrong answer): a QUESTION asked while his picked time
        /// waits for his name or number («هدفع ازاي؟»، «الاستشارة أونلاين؟») is answered, and the time keeps waiting: the same ask
        /// comes back plainly after the answer (not counted as one more ask), with no offer pushed over the time he picked. Only a
        /// question about the office, the price or the law (another request still lets the time go, as before). Switch off: as v1.81.
        /// </summary>
        private bool AnsweredKeepingPick(string pickId, string ask)
        {
            if (!plan.CaseSaidOn || !AsksNow || c is null || pickId == UrgentPick
                || c.Intent is not (Intent.LegalQuestion or Intent.OfficeInfo or Intent.PriceQuestion))
            {
                return false;
            }

            var pending = Intake.Pending;
            AnswerTurn();
            plan.Steps.RemoveAll(s => IsOffer(s.Key));
            if (work is null && Intake.Pending == pending)
            {
                plan.Say(ask);
            }

            return true;
        }

        /// <summary>v1.32 (B-02): a time picked before the name: the name is asked, the time waits for it (no hold yet).</summary>
        private BookingWork? AskNameFor(string pickId)
        {
            Intake.AskNameFor(pickId);
            plan.Say(TextKeys.AskNameBooking);
            return null;
        }

        /// <summary>
        /// v1.32 (B-02): the answer to the name asked at the booking. A name (any length) books the time waiting for it; anything
        /// else asks once more, then the time is booked without the name (as B-02 carried on before).
        /// </summary>
        private void AnswerNameForPick(string pickId)
        {
            if (c is null && pickId == UrgentPick)
            {
                // v1.35 (B-09): a photo instead of the name on the urgent path: no second ask, the call is held without it, and
                // the payment message follows (no receipt can be for this call yet: it had no payment details).
                AnswerMediaProblems();
                State.Person.ContinueWithoutFullName();
                Intake.TakePending();
                work = ContinuePick(UrgentPick); // v1.37: his number first, if his WhatsApp hides it
                return;
            }

            if (c is null)
            {
                // A photo or file instead of the name is not a refusal (B-02): answer the file and ask again without
                // using up the one extra ask; the time keeps waiting.
                AnswerMediaOnly();
                plan.Say(TextKeys.AskNameAgain, TextKeys.AskNameBooking);
                return;
            }

            PersonName? name = null;
            if (c.FullName is { } extracted && PersonName.TryParse(extracted, out var fromAi, minWords: 1))
            {
                name = fromAi;
            }
            else if (c.Intent == Intent.ProvideName || c.IsFallback)
            {
                name = NameGuess.TryRead(PlainText(), out var typed) ? typed : null;
            }

            if (name is null && AnsweredKeepingPick(pickId, TextKeys.AskNameBooking))
            {
                return;
            }

            if (name is null && IsRequest(c.Intent))
            {
                // Another request instead of the name («بكام؟»، «عايز أكلم موظف»): it is answered, and the time is let go
                // (a new pick asks the name again).
                Intake.TakePending();
                AnswerTurn();
                return;
            }

            if (name is not null)
            {
                State.Person.GiveName(name, c.GenderCode); // v1.39: the gender the AI read from that name
            }
            else if (Intake.MayAskNameAgain)
            {
                Intake.AskNameFor(pickId);
                plan.Say(TextKeys.AskNameAgain, TextKeys.AskNameBooking);
                return;
            }
            else
            {
                State.Person.ContinueWithoutFullName();
            }

            Intake.TakePending();
            work = ContinuePick(pickId); // v1.35: the urgent call's first free moment, or the time picked; v1.37: the number first
        }

        /// <summary>
        /// v1.37 (TASK 15, B-02): a client whose WhatsApp hides his number (his key is a BSUID) is asked for it before the
        /// pick is held, once, then again; with it (or for him not needed) the pick goes on: the urgent call's first free
        /// moment (v1.35) or the time picked.
        /// </summary>
        private BookingWork? ContinuePick(string pickId)
        {
            if (!State.Person.WaId.IsPhone && State.Person.PreferredCallPhone is null)
            {
                Intake.AskPhoneFor(pickId, again: false);
                plan.Say(TextKeys.AskPhone);
                return null;
            }

            return HoldPick(pickId);
        }

        private static BookingWork HoldPick(string pickId)
        {
            if (pickId == UrgentPick)
            {
                return new UrgentHold();
            }

            var pick = BookingChoice.Parse(pickId)!;
            return new PickTime(pick.Service!, pick.At!.Value, pick.App);
        }

        /// <summary>
        /// v1.37 (TASK 15): the answer to the number asked at the booking. A number books the pick; another request answers
        /// it and lets the pick go; anything else asks once more, then: a phone or urgent call needs the number, so the office
        /// meeting is offered instead; an office meeting goes on without it.
        /// </summary>
        private void AnswerPhoneForPick(string pickId)
        {
            if (Office.Domain.Common.PhoneNumbers.TryToWaId(PlainText(), out var phone) && State.Person.SetPreferredCallPhone(phone).IsOk)
            {
                Intake.TakePending();
                work = HoldPick(pickId);
                return;
            }

            if (AnsweredKeepingPick(pickId, TextKeys.AskPhone))
            {
                return;
            }

            if (c is not null && IsRequest(c.Intent))
            {
                Intake.TakePending();
                AnswerTurn();
                return;
            }

            if (!Intake.PhoneAskedTwice)
            {
                if (c is null)
                {
                    AnswerMediaProblems();
                }

                Intake.AskPhoneFor(pickId, again: true);
                plan.Say(TextKeys.AskPhoneAgain, TextKeys.AskPhone);
                return;
            }

            Intake.TakePending();
            var call = pickId == UrgentPick || BookingChoice.Parse(pickId)?.Service == BookingService.PhoneVideo;
            if (!call)
            {
                work = HoldPick(pickId);
                return;
            }

            plan.Ask(TextKeys.PhoneNeededForCall, new ReplyChoices(InteractivePayload.Buttons,
                [new ReplyChoice(BookingChoice.Mode(BookingService.Office), TextKeys.BtnBookOffice)]));
        }

        /// <summary>
        /// v1.32 (B-01.1): the welcome with its two buttons, «خدمات المكتب» (the services list) and «أحكي مشكلتي». After
        /// «أهلًا بحضرتك تاني يا …» (<paramref name="back"/>) the question alone. Without the services, the consultation offer.
        /// </summary>
        private void Welcome(bool back = false)
        {
            if (!MayOrder)
            {
                Offer();
                return;
            }

            var key = back ? TextKeys.WelcomeChoose : TextKeys.Welcome;
            plan.Ask(key, WelcomeChoices(), fallback: TextKeys.ConsultationOffer); // never a silent first answer while the welcome is switched off
            Check(Intake.MoveTo(IntakeState.OfferSent));
        }

        /// <summary>
        /// TASK 18 (3.3): «أنا حازم… محتاج إيه؟» never comes bare: the welcome's buttons go under it, so he can always pick.
        /// </summary>
        private void AboutHazem()
        {
            if (!MayOrder)
            {
                plan.Say(TextKeys.AboutHazem);
                return;
            }

            plan.Ask(TextKeys.AboutHazem, WelcomeChoices());
        }

        /// <summary>
        /// The welcome's buttons: «خدمات المكتب» and «💬 أحكي مشكلتي» (v1.32), and v1.116's «📁 أنا موكل حالي» third (WhatsApp shows
        /// three at most) while it and its answer are approved; off in «النصوص», the two as before.
        /// </summary>
        private ReplyChoices WelcomeChoices()
        {
            List<ReplyChoice> choices =
            [
                new(ServiceRow.Id(ServiceRow.Menu), TextKeys.BtnServicesList),
                new(ServiceRow.Id(ServiceRow.Tell), TextKeys.RowTell),
            ];
            if (plan.ClientButtonOn)
            {
                choices.Add(new(ServiceRow.Id(ServiceRow.Client), TextKeys.BtnExistingClient));
            }

            return new ReplyChoices(InteractivePayload.Buttons, choices);
        }

        /// <summary>
        /// v1.116 (the owner, 2026-11-14: «كنت عايز اضيف زرار موكل حالي… بحيث ان لما يدوس عليه يتبعت على طول مهمة ان في حد عايز
        /// يكلم موظف في المكتب», and on the plan «تمام نفّذ»): «📁 أنا موكل حالي» was pressed. No AI: the office at once, with a
        /// current client's task (his own staff member's when his number is on the list, B-14), and with Chatwoot on the
        /// conversation goes to the office as «أكلم حد من المكتب» does (B-12). Hazem neither confirms nor denies that he is a
        /// client (B-04): «بلّغت المكتب إن حضرتك عايز تتابع موضوعك». The neutral text if the answer was switched off since.
        /// </summary>
        public void FollowMatter()
        {
            WordsToOffice();
            plan.Say(TextKeys.ExistingClientFollow, TextKeys.ExistingMatter);
            plan.Task(PendingTask.ExistingClientMessage, list.ExistingClient?.StaffId);
            Check(Intake.MoveTo(IntakeState.HandedToStaff));
            if (handoffEnabled)
            {
                Check(State.Conversation.ClientAskedForStaff()); // B-12: Hazem stays silent from now on
            }
        }

        /// <summary>
        /// TASK 18 (3.3): a booking step is on the screen (the call's app or the free times), or the offer was his last answer.
        /// An office question then gets its answer alone: a new offer would replace the step he is on, or repeat itself.
        /// </summary>
        private bool OfferWouldStack =>
            situation.RepliedLast(TextKeys.AskCallApp) || situation.RepliedLast(TextKeys.AskCallAppPhone) || situation.RepliedLast(TextKeys.BookingChooseSlot)
            || OfferKeys.Any(situation.RepliedLast);

        /// <summary>v1.32: the welcome's «خدمات المكتب» button.</summary>
        public void ShowServices() => ServicesMenu();

        /// <summary>
        /// TASK 09 (B-05): a receipt image was attached (<paramref name="outcome"/>), or a PDF came while a
        /// booking waits for a receipt (null: Hazem asks for an image, P7). Like a press, the words go to the office.
        /// </summary>
        public void RespondToReceipt(ReceiptOutcome? outcome)
        {
            WordsToOffice();
            if (outcome is null)
            {
                plan.Say(TextKeys.ReceiptSendImage);
                return;
            }

            if (outcome is { OrderId: not null, Status: ReceiptStatus.OrderReceived or ReceiptStatus.Exists })
            {
                // B-16.5: the work starts after a person found the money (never «اتأكد الدفع»).
                plan.Say(TextKeys.ServiceReceiptReceived, Fill: new Dictionary<string, string>
                {
                    ["service"] = ServiceKind.ByCode(outcome.OrderKind)?.Name ?? "الخدمة",
                });
                return;
            }

            work = new Receipted(outcome);
        }

        /// <summary>
        /// TASK 10 (B-16.2): documents for a service order. The first ones: «استلمت…» and a task for the lawyer or
        /// the manager to price it; more later: «استلمت المستند ✅». Words with them go to the office.
        /// </summary>
        public void RespondToDocuments(AddFileOutcome documents)
        {
            WordsToOffice();
            switch (documents.Status)
            {
                case AddFileStatus.First:
                    plan.Say(TextKeys.ServiceFilesReceived);
                    plan.Task(PendingTask.ServicePricing);
                    break;
                case AddFileStatus.More:
                    plan.Say(TextKeys.MediaReceived, Fill: new Dictionary<string, string> { ["media"] = "المستند" });
                    break;
            }
        }

        /// <summary>
        /// TASK 11 (B-11): the answer to the Urfi question waiting (a button, or the typed ages), read without the AI.
        /// </summary>
        public void RespondToUrf(UrfAnswer? answer)
        {
            if (answer is not null)
            {
                WordsToOffice();
            }

            // v1.79: a button of a question asked before (not the one waiting) is his answer to THAT question, as if he typed it
            if (answer is not null && Urf is { State: UrfCase.Collecting } open && answer.Step != open.Step)
            {
                RespondToOldUrfButton(answer);
                return;
            }

            var (next, how) = answer is not null ? UrfRules.Answer(Urf!, answer) : UrfRules.Ages(Urf!, AiInput.Build(turn), understanding);
            Urf = next;
            UrfChanged = true;
            // v1.85: typed words that picked this answer may say more of his case («اول جوازه وهجيب معاها اخوها والشهود صحابي»):
            // a question in them is answered as any asked one (v1.84), and what he said is kept, so the case goes on from there
            if (answer is not null && WordsRead is not null && plan.CaseSaidOn && next.State == UrfCase.Collecting)
            {
                if (AnswerAsked())
                {
                    return;
                }

                if (WithUrfFacts(next) is var after && after != next)
                {
                    Urf = after;
                    how = UrfRules.NextOf(after);
                }
            }

            AfterUrf(how);
        }

        /// <summary>
        /// An Urfi button from a question that no longer waits. v1.79 (Nehad's chat: «الأب» pressed while the name for his time
        /// waited got «تحت أمرك، قولّي المطلوب», and the name was never asked again): the press is his words, read as typed ones
        /// are (v1.74): an answer that changes the case is said back («تمام، عدّلت…») and the case goes on; at a held or paid time
        /// the change goes to the office (v1.62). One that changes nothing that matters (a guardian for a widow, the same answer)
        /// only brings back the question waiting (the name, the Urfi step). Nothing waiting: «تحت أمرك، قولّي المطلوب» as before.
        /// </summary>
        public void RespondToOldUrfButton(UrfAnswer? pressed = null)
        {
            WordsToOffice();
            var (past, guard, wit) = pressed?.Step switch
            {
                UrfStep.WifePast => (pressed.Value, null, null),
                UrfStep.Guardian => ((string?)null, pressed.Value, (string?)null),
                UrfStep.Witnesses => (null, null, pressed.Value),
                _ => ((string?)null, (string?)null, (string?)null),
            };
            if (urfOn && Urf is { } running && (past ?? guard ?? wit) is not null)
            {
                if (UrfRules.ChangesBooked(running, past, guard, wit))
                {
                    plan.Say(TextKeys.ServiceCheck);
                    plan.Task(PendingTask.UrfHelp);
                    Check(Intake.MoveTo(IntakeState.HandedToStaff));
                    return;
                }

                var now = UrfRules.ApplyFacts(running, past, guard, wit);
                var changed = UrfRules.Corrected(running, now);
                if (now.State != running.State || now.Step != running.Step || changed is not null)
                {
                    Urf = now;
                    UrfChanged = true;
                    if (changed is not null && now.State is not (UrfCase.RejectedAge or UrfCase.RejectedGuardian))
                    {
                        plan.Say(TextKeys.UrfAnswerCorrected, Fill: new Dictionary<string, string> { ["changed"] = changed });
                        urfCorrected = true;
                    }

                    AfterUrf(UrfRules.NextOf(now));
                    return;
                }
            }

            // v1.82: «أيوه» under «ينفع الأب؟» after the refusal for no guardian opens the case again, as his words would (v1.72)
            if (urfOn && plan.CaseSaidOn && MayBook && Urf is null && ageRefusal?.Case is { State: UrfCase.RejectedGuardian } refused
                && UrfRules.ApplyFacts(refused, past, guard, wit) is { State: not (UrfCase.RejectedAge or UrfCase.RejectedGuardian) } again)
            {
                Reopen(refused, again);
                return;
            }

            // v1.82: «لا» under «ينفع الأب؟» changes nothing: the case as it is (the question waiting, the times again), or the refusal
            if (urfOn && plan.CaseSaidOn && pressed is { Step: UrfStep.Guardian, Value: UrfAnswer.GuardianNo })
            {
                if (Urf is { } open)
                {
                    AfterUrf(UrfRules.NextOf(open));
                }
                else if (ageRefusal is { Case.State: UrfCase.RejectedGuardian } closed && closed.ClosingReplies < UrfRules.MaxClosingReplies)
                {
                    plan.Say(closed.ClosingKey);
                }

                return;
            }

            if (!AskWaitingAgain())
            {
                plan.Say(TextKeys.UrfUnclear);
            }
        }

        /// <summary>
        /// v1.72: a case refused for no guardian goes on with the answer that changed it. v1.82 (Ahmed Amin's chat: «ابوها موجود» got
        /// the price with no word on what changed): that answer is said back first («تمام، عدّلت الولي يبقى الأب ✅»), as any
        /// correction (v1.75), then the next question or the price and times.
        /// </summary>
        private void Reopen(UrfCase refused, UrfCase again)
        {
            Check(Intake.MoveTo(IntakeState.InServiceFlow));
            Urf = again;
            UrfChanged = true;
            if (plan.CaseSaidOn && UrfRules.Corrected(refused, again) is { } changed) // off: as v1.81, the next question only
            {
                plan.Say(TextKeys.UrfAnswerCorrected, Fill: new Dictionary<string, string> { ["changed"] = changed });
                urfCorrected = true;
            }

            AfterUrf(UrfRules.NextOf(again));
        }

        /// <summary>TASK 20 (v1.84): what the AI read of the Urfi case this turn, the latest per field (nothing with understanding off).</summary>
        /// <summary>v1.90 (hazem.urf_case_said on): the AI read that this message asks something (off: never, as v1.81).</summary>
        private bool AsksNow => understanding && plan.CaseSaidOn && (answering ?? WordsRead ?? c)?.Call?.Answer?.Asks == true;

        private UrfFacts Said => !understanding || (answering ?? (plan.CaseSaidOn ? WordsRead : null))?.Call?.Answer is not { } a ? UrfFacts.None
            : plan.CaseSaidOn ? UrfFacts.Of(UrfFacts.Quoted(a.CaseSaid, ClientWords))
            : UrfFacts.Fields(a.UrfWifePast, a.UrfGuardian, a.UrfWitnesses, a.UrfHusbandAge, a.UrfWifeAge); // off: v1.81's fields

        /// <summary>
        /// TASK 20 (v1.84, the owner: «عايز حلول عامه»): a question about one answer of his Urfi case («ينفع ابوها؟»، «ينفع أجيب الشهود؟»،
        /// «لو مطلقة ينفع؟»، «لو هي 17 ينفع؟») is answered by the case's own rules (<see cref="UrfRules.Try"/>), never sent to the
        /// office, and never changes the case. What he SAID in the same turn is taken first (said back when corrected). The guardian
        /// (v1.82): «أيوه، الأب ينفع يبقى الولي. هو هيحضر معاكم وموافق؟» with «أيوه» (that guardian, a refused case too) / «لا»
        /// (nothing changes). Another field: «أيوه، … ينفع ✅» then the question waiting. A rule that refuses: its «cannot», nothing
        /// closes. Only while a marriage's case may still change, or was refused for no guardian.
        /// </summary>
        private bool AnswerAsked()
        {
            var said = Said;
            if (!urfOn || !MayBook || !plan.CaseSaidOn || !plan.CaseAnswersOn || said.Questions.Count == 0)
            {
                return false;
            }

            var running = Urf is { IsMarriage: true } open
                          && (open.State == UrfCase.Collecting || open.State == UrfCase.DocumentsPending && open.AppointmentId is null)
                ? open
                : null;
            // a time held or paid: the question is still answered (nothing changes; a change after it is the office's, v1.62)
            var held = Urf is { IsMarriage: true } h && (h.State is UrfCase.Booked or UrfCase.Approved || h.State == UrfCase.DocumentsPending)
                ? h
                : null;
            var refused = Urf is null && ageRefusal?.Case is { State: UrfCase.RejectedGuardian } r ? r : null;
            if ((running ?? held ?? refused) is not { } c)
            {
                return false;
            }

            if (running is null && held is not null && said.Any && UrfRules.ChangesBooked(held, said))
            {
                return false; // he changes an answer too: the office takes it (UrfFactsSaid)
            }

            // what he said with it is kept first (v1.60), and said back when it corrects an answer (v1.75)
            if (running is not null && said.Any)
            {
                var now = UrfRules.ApplyFacts(running, said);
                if (now.State is UrfCase.RejectedAge or UrfCase.RejectedGuardian)
                {
                    return false; // a refusal says itself (UrfFactsSaid)
                }

                if (now != running)
                {
                    Urf = now;
                    UrfChanged = true;
                    if (UrfRules.Corrected(running, now) is { } changed)
                    {
                        plan.Say(TextKeys.UrfAnswerCorrected, Fill: new Dictionary<string, string> { ["changed"] = changed });
                        urfCorrected = true;
                    }

                    c = now;
                }
            }

            // v1.87: every question he asked is answered, in his order; the guardian's «هو هيحضر معاكم وموافق؟» last, with its buttons
            var answers = said.Questions.Select(q => UrfRules.Try(c, q)).OfType<UrfAskAnswer>().ToList();
            if (answers.Count == 0)
            {
                return false;
            }

            var waiting = c.State == UrfCase.Collecting && c == Urf ? c.Step : null;
            var closed = false;
            foreach (var answer in answers.Where(x => x.What != UrfAskAnswer.GuardianCan))
            {
                switch (answer.What)
                {
                    case UrfAskAnswer.GuardianCannot:
                        plan.Say(TextKeys.UrfGuardianCannot, Fill: new Dictionary<string, string> { ["who"] = HisWord(answer.Value) });
                        break;
                    // v1.86 (Ahmed Amin's chat: «هو لازم حد يجي معاها من اهلها؟» got the closing «نعتذر لحضرتك… لو محتاج أي خدمة تانية»
                    // while his case was open): with the case still open the rule is said as an answer, and the question waiting
                    // comes again; only a refused or a held case keeps the policy said whole
                    case UrfAskAnswer.GuardianNone when waiting is not null && plan.GuardianNeededOn:
                        plan.Say(TextKeys.UrfGuardianNeeded);
                        break;
                    case UrfAskAnswer.GuardianNone:
                        plan.Say(TextKeys.UrfGuardianClosed); // the policy, said whole; nothing closes, it is a question
                        closed = true;
                        break;
                    case UrfAskAnswer.AgeCannot:
                        plan.Say(TextKeys.UrfAgeCannot);
                        break;
                    // v1.90 (Ahmed Amin's chat: «لازم يكون في شهود؟ ولا ممكن نعمل العقد بينا إحنا الاتنين بس؟» asked three times):
                    // the office's rule, then the question waiting; the text not approved yet: «المستشار هيوضح…» as before
                    case UrfAskAnswer.WitnessesNeeded:
                        plan.Say(plan.WitnessesNeededOn ? TextKeys.UrfWitnessesNeeded : TextKeys.UrfQuestionLater);
                        break;
                    default:
                        plan.Say(TextKeys.UrfOptionCan, Fill: new Dictionary<string, string> { ["option"] = answer.Value! });
                        break;
                }
            }

            if (answers.FirstOrDefault(x => x.What == UrfAskAnswer.GuardianCan) is { } can)
            {
                plan.Ask(TextKeys.UrfGuardianCan, new ReplyChoices(InteractivePayload.Buttons,
                [
                    new ReplyChoice(UrfAnswer.Id(UrfStep.Guardian, can.Value!), TextKeys.BtnYes),
                    new ReplyChoice(UrfAnswer.Id(UrfStep.Guardian, UrfAnswer.GuardianNo), TextKeys.BtnNo),
                ]), Fill: new Dictionary<string, string> { ["guardian"] = UrfCase.GuardianName(can.Value) });
                return true;
            }

            if (waiting is not null && !closed)
            {
                AskUrf(waiting); // the question waiting, plainly (never «علشان نكمّل…»: he was just answered)
            }

            return true;
        }

        /// <summary>v1.84: {{who}} is his own word for the relative, only when it is in his message (never the AI's), else «القريب ده».</summary>
        private string HisWord(string? word)
        {
            var text = AiInput.Build(turn) ?? "";
            return word is { Length: > 1 and <= 20 } w && !w.Any(char.IsDigit) && text.Contains(w.Trim(), StringComparison.Ordinal)
                ? w.Trim()
                : "القريب ده";
        }

        /// <summary>v1.60: the case with what the client said in this message (witnesses, her past, her guardian) kept in it.</summary>
        private UrfCase WithUrfFacts(UrfCase u)
        {
            var said = Said;
            if (!said.Any)
            {
                return u;
            }

            var changed = UrfRules.ApplyFacts(u, said);
            UrfChanged |= changed != u;
            return changed;
        }

        /// <summary>
        /// v1.60: the client said something about the running Urfi case. It is kept; and when this message is only that (a
        /// choice, nothing asked), the price and times or the next question go at once from the case as it is now. A question
        /// or a stance keeps its own answer (the case is still changed).
        /// </summary>
        private bool UrfFactsSaid(Classification turnClass, UrfCase running)
        {
            // v1.62: a change to a case with its time held or confirmed is the office's: it is told (the price paid, the documents)
            if (Said is { Any: true } said && UrfRules.ChangesBooked(running, said))
            {
                plan.Say(TextKeys.ServiceCheck); // said back in his words by the writer: what he wants changed, and the office answers
                plan.Task(PendingTask.UrfHelp);
                Check(Intake.MoveTo(IntakeState.HandedToStaff));
                return true;
            }

            var now = WithUrfFacts(running);
            if (now == running)
            {
                return false;
            }

            Urf = now;
            // v1.75 (the owner: «خلي الرد يكون معبر ويشمل كل الكيسزز»): an answer he corrected is said back first, then the case
            // goes on (the next question plainly, or the price again); a refusal says itself
            if (now.State is not (UrfCase.RejectedAge or UrfCase.RejectedGuardian) && UrfRules.Corrected(running, now) is { } changed)
            {
                plan.Say(TextKeys.UrfAnswerCorrected, Fill: new Dictionary<string, string> { ["changed"] = changed });
                urfCorrected = true;
            }

            // v1.74: a correction that refuses the case (under 18, no guardian for a first marriage) is always said, whatever else
            // the message asked: the case cannot go on
            if (now.State is UrfCase.RejectedAge or UrfCase.RejectedGuardian)
            {
                AfterUrf(UrfRules.NextOf(now));
                return true;
            }

            if (turnClass.Intent is not (Intent.ServiceByName or Intent.Other) || UnderstandingV2.StanceOf(turnClass.Call?.Answer) != Stance.None)
            {
                return false;
            }

            AfterUrf(UrfRules.NextOf(now));
            return true;
        }

        /// <summary>B-11: «عايز جواز / طلاق عرفي»: a new case, or the one already running picks up where it was.</summary>
        private void StartUrf(string kind)
        {
            // 2026-12-23 (Chatwoot conversation 660; the owner: «اهم حاجه حل عام»): every way into an Urfi case ends here, so
            // here a case of this kind refused in the last 24 hours (B-11.1) is never started again empty, whatever the AI read
            // the message as («يعني مطلوب حد من اهل الزوجه كشاهد؟» was office_info and asked the ages twice more). What the
            // message changes goes on from the refused case, with every answer it holds (v1.72, v1.114); anything else gets the
            // closing text that says the rule, twice at most, then silence (B-11.1).
            if (ageRefusal?.Case is { } refused && refused.Kind == kind)
            {
                if (WithUrfFacts(refused) is { State: not (UrfCase.RejectedAge or UrfCase.RejectedGuardian) } again)
                {
                    Reopen(refused, again);
                }
                else if (ageRefusal.ClosingReplies < UrfRules.MaxClosingReplies)
                {
                    plan.Say(ageRefusal.ClosingKey);
                }

                return;
            }

            Check(Intake.MoveTo(IntakeState.InServiceFlow));
            if (urfOpen?.FirstOrDefault(c => c.Kind == kind) is { } open) // one running case per kind (urf_cases_one_open)
            {
                Urf = WithUrfFacts(open);
                if (!AgesSaidWithRequest())
                {
                    AfterUrf(UrfRules.NextOf(Urf));
                }

                return;
            }

            Urf = WithUrfFacts(UrfCase.Start(State.Person.Id, kind));
            UrfChanged = true;
            if (!AgesSaidWithRequest())
            {
                AfterUrf(UrfRules.NextOf(Urf));
            }
        }

        /// <summary>
        /// v1.71 (Ahmed Amin's chat: «عايز اتجوز عرفي الزوجه 20 سنه وانا 40 سنه» was asked the ages): the two ages written in the
        /// message that asks for the Urfi contract are its answer, as the typed answer to the question is (the under-18 refusal too).
        /// v1.72: or the ages the AI read from the chat («منا قولتلك» after he said them), checked by the same rules. Neither:
        /// false, and the question is asked as before.
        /// </summary>
        private bool AgesSaidWithRequest()
        {
            if (Urf is not { State: UrfCase.Collecting, Step: UrfStep.Ages } u || AgesText() is not { } said)
            {
                return false;
            }

            var (next, how) = UrfRules.Ages(u, said, understanding);
            Urf = next;
            UrfChanged = true;
            AfterUrf(how);
            return true;
        }

        /// <summary>v1.72: the ages in his words (two numbers the code reads), else the two the AI read from the chat, as words.</summary>
        private string? AgesText()
        {
            var said = AiInput.Build(turn);
            if (UrfAges.Parse(understanding && said is not null ? NumberWords.ToDigits(said) : said) is not null)
            {
                return said;
            }

            return Said is { HusbandAge: { } h, WifeAge: { } w }
                ? $"الزوج {h} والزوجة {w}"
                : null;
        }

        /// <summary>
        /// TASK 11 (B-11): the case's first documents → «استلمت» and the lawyer's review task; more later → «استلمت المستند».
        /// Words with them go to the office.
        /// </summary>
        public void RespondToUrfDocuments(AddFileOutcome documents)
        {
            WordsToOffice();
            switch (documents.Status)
            {
                case AddFileStatus.First:
                    plan.Say(TextKeys.UrfDocumentsReceived);
                    plan.Task(PendingTask.UrfReview);
                    break;
                case AddFileStatus.More:
                    plan.Say(TextKeys.MediaReceived, Fill: new Dictionary<string, string> { ["media"] = "المستند" });
                    break;
            }
        }

        private void AfterUrf(UrfNext next)
        {
            var c = Urf!;

            // v1.119 (the owner: «لو هي مطلقة أو أرملة… لازم يكون في وثيقة… تجيبها المكتب… في كده تنبيه»): when this turn made her
            // divorced, khul'd or a widow (an answer, words in her first message, or a correction to another past), she hears at
            // once which paper to bring to the office on the day, before the next question or the offer. Once per change.
            if (next is UrfNext.Ask or UrfNext.Book && !urfPaperSaid && c.IsMarriage
                && UrfCase.Paper(c.WifePast) is { } paper && paper != urfPaperBefore)
            {
                plan.Say(TextKeys.UrfBringPaper, Fill: new Dictionary<string, string> { ["paper"] = paper });
                urfPaperSaid = true;
            }

            // v1.89 (the v1.88 replay: «بكام؟» then «منا قولتلك اول جوازه» reached the office): after an answer to what he asked
            // in this same reply, the question waiting comes back as it is, never counted as sent again (the reply is not the
            // same); «علشان نكمّل…» and the office stay for the messages that leave it unanswered. Switch off: as v1.81.
            if (next == UrfNext.Ask && plan.CaseSaidOn && plan.Steps.Any(s => !IsGreeting(s.Key)))
            {
                AskUrf(c.Step);
                return;
            }

            // v1.90 (Ahmed Amin's chat: «لازم يكون في شهود؟…» under the ages question got «اكتبلي السن بالأرقام»): he ASKED something
            // and nothing answered it. He did not fail to answer, so never «again» and never the office: «المستشار هيوضح النقطة دي
            // لحضرتك في الميعاد.», then the question waiting as it is (an answered question, v1.89). The AI says he asks (asks).
            if (next == UrfNext.Ask && AsksNow && plan.QuestionLaterOn)
            {
                plan.Say(TextKeys.UrfQuestionLater);
                AskUrf(c.Step);
                return;
            }

            switch (next)
            {
                // v1.46 (the forbidden rule 2 for the Urfi questions): the question he got last time is never sent the same
                // way again. The second time it comes with «علشان نكمّل…» (the ages: «اكتبلي السن بالأرقام…»); the third
                // time the office takes it, as two unclear answers do.
                case UrfNext.Ask when AskedUrfAgain(c.Step) && !urfCorrected:
                    HandToOffice(TextKeys.UnclearAgain, PendingTask.UrfHelp);
                    break;
                case UrfNext.Ask when c.Step == UrfStep.Ages && situation.RepliedLast(TextKeys.UrfAskAges) && !urfCorrected:
                    plan.Say(TextKeys.UrfAgesAgain);
                    break;
                case UrfNext.Ask when UrfQuestion(c.Step) is { } asked && situation.RepliedLast(asked) && !urfCorrected:
                    plan.Say(TextKeys.UrfStepAgain);
                    AskUrf(c.Step);
                    break;
                case UrfNext.Ask:
                    AskUrf(c.Step);
                    break;
                case UrfNext.AskAgesAgain:
                    plan.Say(TextKeys.UrfAgesAgain);
                    break;
                case UrfNext.Help:
                    HandToOffice(TextKeys.UnclearAgain, PendingTask.UrfHelp);
                    break;
                case UrfNext.RejectAge:
                    plan.Say(TextKeys.UrfUnderAge); // closed: no price, no time
                    break;
                case UrfNext.RejectGuardian:
                    plan.Say(TextKeys.UrfNoGuardian); // the office's policy, never «the law»
                    break;
                case UrfNext.Redirect:
                    Offer(askTopic: false); // B-11 divorce: the consultation only
                    break;
                case UrfNext.Book:
                    // B-11.6 (1.15): the price, the documents and the free times in the office; the pick holds it (B-08).
                    var service = booking!.Fit(c.Service);
                    work = new OfferTimes(service, null, TextKeys.UrfChooseSlot, null, new Dictionary<string, string>
                    {
                        ["service"] = service.Name,
                        ["amount"] = BookingWords.Money(service.Amount),
                        ["documents"] = c.Documents(),
                    });
                    Check(Intake.MoveTo(IntakeState.OfferSent));
                    break;
            }
        }

        /// <summary>v1.46: the step's question was already asked again last time (the ages' «بالأرقام», or «علشان نكمّل…»).</summary>
        private bool AskedUrfAgain(string? step) => step == UrfStep.Ages
            ? situation.RepliedLast(TextKeys.UrfAgesAgain)
            : situation.RepliedLast(TextKeys.UrfStepAgain) && UrfQuestion(step) is { } asked && situation.RepliedLast(asked);

        private static string? UrfQuestion(string? step) => step switch
        {
            UrfStep.Ages => TextKeys.UrfAskAges,
            UrfStep.WifePast => TextKeys.UrfAskWifePast,
            UrfStep.Guardian => TextKeys.UrfAskGuardian,
            UrfStep.Witnesses => TextKeys.UrfAskWitnesses,
            UrfStep.HasCopy => TextKeys.UrfAskCopy,
            UrfStep.Agreed => TextKeys.UrfAskAgreed,
            UrfStep.Children => TextKeys.UrfAskChildren,
            _ => null,
        };

        /// <summary>B-11: one question per message; the closed ones as buttons (or a list for the guardian).</summary>
        private void AskUrf(string? step)
        {
            ReplyChoice Btn(string value, string key) => new(UrfAnswer.Id(step!, value), key);
            ReplyChoices YesNo() => new(InteractivePayload.Buttons, [Btn("yes", TextKeys.BtnYes), Btn("no", TextKeys.BtnNo)]);
            switch (step)
            {
                case UrfStep.Ages:
                    plan.Say(TextKeys.UrfAskAges);
                    break;
                case UrfStep.WifePast:
                    plan.Ask(TextKeys.UrfAskWifePast, new ReplyChoices(InteractivePayload.Buttons,
                        [Btn("first", TextKeys.BtnUrfFirst), Btn("divorced", TextKeys.BtnUrfDivorced), Btn("widow", TextKeys.BtnUrfWidow)]));
                    break;
                // v1.87 (Ahmed Amin's chat: «اخو العروسه مش هيجي» got the question with «الأخ» in it again): asked without the
                // guardians he said will not come, in the owner's words for the second time
                case UrfStep.Guardian when Urf is { } u && u.Out.Count > 0 && plan.GuardianOtherOn:
                    var left = new[] { "father", "brother", "uncle" }.Where(g => !u.Out.Contains(g)).ToList();
                    plan.Ask(TextKeys.UrfAskGuardianOther, new ReplyChoices(InteractivePayload.List,
                        [.. left.Select(g => Btn(g, g switch { "father" => TextKeys.BtnUrfFather, "brother" => TextKeys.BtnUrfBrother, _ => TextKeys.BtnUrfUncle })),
                            Btn("none", TextKeys.BtnUrfNoGuardian)], TextKeys.BtnUrfGuardianList),
                        Fill: new Dictionary<string, string> { ["options"] = string.Join("، ولا ", left.Select(UrfCase.GuardianName)) });
                    break;
                case UrfStep.Guardian:
                    plan.Ask(TextKeys.UrfAskGuardian, new ReplyChoices(InteractivePayload.List,
                    [
                        Btn("father", TextKeys.BtnUrfFather), Btn("brother", TextKeys.BtnUrfBrother), Btn("uncle", TextKeys.BtnUrfUncle),
                        Btn("none", TextKeys.BtnUrfNoGuardian),
                    ], TextKeys.BtnUrfGuardianList));
                    break;
                case UrfStep.Witnesses:
                    plan.Ask(TextKeys.UrfAskWitnesses, new ReplyChoices(InteractivePayload.Buttons,
                        [Btn("own", TextKeys.BtnUrfWitnessOwn), Btn("office", TextKeys.BtnUrfWitnessOffice)]));
                    break;
                case UrfStep.HasCopy:
                    plan.Ask(TextKeys.UrfAskCopy, YesNo());
                    break;
                case UrfStep.Agreed:
                    plan.Ask(TextKeys.UrfAskAgreed, YesNo());
                    break;
                case UrfStep.Children:
                    plan.Ask(TextKeys.UrfAskChildren, YesNo());
                    break;
            }
        }

        /// <summary>
        /// Words typed or said with a press or a receipt are not lost: the panel shows the turn's words with its task. v1.112
        /// (Ahmed Amin's ID photo with «دي صوره البطاقه» and the car's details got «رسالة غير واضحة» beside its pricing task; the
        /// owner: «اعمل كدا»): they go with the turn's own task when it makes one (its pricing, its Urfi review…), else with a
        /// task of their own named for what they are (attached_message), never «unclear». Decided once the turn's work is done
        /// (<see cref="WordsGoWithTheTurn"/>).
        /// </summary>
        private void WordsToOffice() =>
            wordsWith |= turn.Messages.Any(m => m.Type == MessageType.Text && !string.IsNullOrWhiteSpace(m.Text)
                                                || !string.IsNullOrWhiteSpace(m.Caption)
                                                || m.Transcript is { Status: Transcript.Done, Text.Length: > 0 });

        /// <summary>v1.112: words came with a press, a receipt or a file (<see cref="WordsToOffice"/>).</summary>
        private bool wordsWith;

        /// <summary>v1.112: after the turn's work (its booking's too), the words that came with a press or a file reach the office.</summary>
        public void WordsGoWithTheTurn()
        {
            if (wordsWith && plan.Tasks.Count == 0)
            {
                plan.Task(PendingTask.AttachedMessage);
            }
        }

        /// <summary>
        /// v1.70: after the warning, the question that still waits for his answer, in its approved words: the name for the time he
        /// picked, the welcome's name, or the Urfi question on its step. Nothing when no question waits.
        /// </summary>
        private bool AskWaitingAgain()
        {
            if (Intake.PickWaitingForName is not null && !State.Person.NameSettled)
            {
                plan.Say(TextKeys.AskNameBooking);
                return true;
            }

            if (Intake.State == IntakeState.AwaitingName)
            {
                plan.Say(TextKeys.WelcomeAskName);
                return true;
            }

            if (urfOn && Urf is { State: UrfCase.Collecting } u && UrfQuestion(u.Step) is not null)
            {
                AskUrf(u.Step);
                return true;
            }

            return false;
        }

        public void Respond(bool firstContact)
        {
            // S-01: insults or spam — a warning once, then silence for good (the manager unmutes).
            if (c?.Intent == Intent.Abusive)
            {
                if (State.Conversation.AbuseSeen())
                {
                    plan.Say(TextKeys.AbuseWarning);
                    plan.Task(PendingTask.Complaint);
                    AskWaitingAgain(); // v1.70: the question he was asked comes back (Nehad's chat: the name was never asked again)
                }

                return;
            }

            Intake.RecordMatter(c?.Matter is { } m ? Classification.Code(m) : null, c?.Subtype is { } st ? Classification.Code(st) : null);
            Intake.NoteSenderRole(c is null ? null : Classification.Code(c.Role));

            // B-14.2: the lawyer's direct list — no name question, a task for the lawyer.
            if (list.LawyerDirect)
            {
                if (!Intake.IsClassified)
                {
                    Check(Intake.Classify(ClientType.LawyerDirect));
                }

                plan.Say(TextKeys.LawyerDirectReceived);
                plan.Task(PendingTask.LawyerDirectMessage);
                return;
            }

            // v1.31 (B-01.7): a returning client (his last request finished, a new intake): «أهلًا بحضرتك تاني يا …», then
            // what a new client gets after his name (B-01.3 / B-01.4): his request if he said one, else the services list.
            // A thanks or a goodbye is answered as it is, without the welcome.
            if (returning)
            {
                if (c?.Intent == Intent.ThanksOrClosing)
                {
                    Answer(c);
                    return;
                }

                // v1.32: a client who never gave his name is welcomed as a new one
                var first = ReturningClient.FirstName(State.Person);
                if (first is not null)
                {
                    plan.Say(TextKeys.WelcomeBack, Fill: new Dictionary<string, string> { ["first_name"] = first });
                }

                if (c is not null && IsRequest(c.Intent))
                {
                    Answer(c);
                }
                else
                {
                    Welcome(back: first is not null);
                }

                AnswerMediaProblems();
                return;
            }

            // v1.32 (B-02): the name asked at the booking: this message answers it, and the time waiting is booked.
            if (Intake.PickWaitingForName is { } pickId && !State.Person.NameSettled)
            {
                AnswerNameForPick(pickId);
                return;
            }

            // v1.37 (TASK 15): the number asked at the booking (his WhatsApp hides it).
            if (Intake.PickWaitingForPhone is { } phonePick)
            {
                AnswerPhoneForPick(phonePick);
                return;
            }

            // v1.39 (TASK 16): a general message from a client with something open: his situation first, never a new offer.
            if (AnswerSituation())
            {
                AnswerMediaProblems();
                return;
            }

            // v1.32 (B-01.1): the first message from an unknown number: no name question any more (it is asked at the
            // booking). A request is answered at once; anything else (a greeting, «ألو», a name, a photo) gets the welcome
            // with its two buttons. A name said on the way is kept.
            // v1.32: a name the client tells on the way (any message, before the booking asks it) is kept
            var named = !State.Person.NameSettled && Intake.State != IntakeState.AwaitingName
                        && c?.FullName is { } said && PersonName.TryParse(said, out var given, minWords: 1) && State.Person.GiveName(given, c.GenderCode);
            if ((firstContact || Intake.State == IntakeState.New) && (!State.Person.NameSettled || named))
            {
                Check(Intake.Classify(TypeOf()));
                if (AnswerByType())
                {
                    return;
                }

                if (Intake.ClientType == ClientType.ExistingClient || (c is not null && (IsRequest(c.Intent) || c.Intent == Intent.Abusive)))
                {
                    AnswerTurn();
                    return;
                }

                Welcome();
                AnswerMediaProblems();
                return;
            }

            if (Intake.State == IntakeState.New)
            {
                Check(Intake.Classify(TypeOf())); // known number with its name settled (B-01.5)
                if (AnswerByType())
                {
                    return;
                }

                AnswerTurn();
                return;
            }

            if (Intake.State == IntakeState.AwaitingName)
            {
                if (c is null)
                {
                    // A photo or file instead of the name is not a refusal (B-02): answer the file and
                    // ask again without using up the one extra ask.
                    AnswerMediaOnly();
                    plan.Say(TextKeys.AskNameAgain, TextKeys.WelcomeAskName);
                    return;
                }

                if (!HandleName(c))
                {
                    return; // asked for the name again
                }

                var pending = Intake.TakePending();
                Check(Intake.Classify(TypeOf())); // B-14 order (TASK 05a)
                if (AnswerByType())
                {
                    return;
                }

                if (Intake.ClientType == ClientType.ExistingClient)
                {
                    AnswerExistingClient(pending is not null ? ToClassification(pending) : c);
                    return;
                }

                if (pending is not null)
                {
                    Answer(ToClassification(pending));
                }
                else if (IsRequest(c.Intent))
                {
                    Answer(c);
                }
                else
                {
                    ServicesMenu(); // B-01.3 (1.30): the office's services; the consultation offer when they cannot be ordered
                }

                AnswerMediaProblems();
                return;
            }

            if (AnswerByType())
            {
                return;
            }

            AnswerTurn();
        }

        /// <summary>
        /// v1.39 (TASK 16, 3.1): a greeting, «عايز استشارة», an unclear message, «فاكرني؟» or «ميعادي امتى؟» from a client with
        /// something open is answered with his situation; the topic he then tells reaches the office for that item
        /// («وصلت ✅ وهتبقى قدام المستشار»); «عاوز احكي مشكلتي» asks for it. A precise request (another service, a price,
        /// cancel, a person) goes on as before. True when the turn was answered here.
        /// </summary>
        /// <summary>
        /// v1.79 (the sweep: «لا خليها مكالمة عادية مش واتساب» at a held time got «تغيّر الميعاد ولا تلغيه؟»; v1.80: then the
        /// situation's reply, where the writer said «المكالمة هتبقى عادية» and nothing changed): the call he wants for his held or
        /// paid time, read with the chat, whatever the AI called the message (a change, a consultation, any other words). It is
        /// checked against the booked call by the booking work: another one goes to the office; the same one shows his time.
        /// </summary>
        private bool CallAppAtHeldTime(Classification turnClass)
        {
            if (!MayBook || !understanding || turnClass.Call?.Answer?.CallApp is not { } wants || CallApp.ByShort(CallApp.Short(wants)) != wants
                || situation.Kind is not (SituationKind.HeldUnpaid or SituationKind.Confirmed)
                || turnClass.Intent is not (Intent.RescheduleOrCancel or Intent.ConsultationRequest or Intent.Other or Intent.ServiceByName))
            {
                return false;
            }

            work = new CallAppChange(wants);
            return true;
        }

        private bool AnswerSituation()
        {
            if (!situation.HasOpenItem || c is null || list.LawyerDirect || Intake.ClientType is ClientType.Colleague or ClientType.Press
                    or ClientType.Vendor)
            {
                return false;
            }

            if (CallAppAtHeldTime(c))
            {
                return true;
            }

            // v1.43: an order still waiting for his papers is nothing the office works on yet: it is told only when he asks
            // («طلبي وصل لفين؟»), never instead of the answer to anything else he says.
            if (situation is { Kind: SituationKind.Order, Facts.Order.State: "collecting" } && c.Intent != Intent.MyStatus)
            {
                return false;
            }

            switch (c.Intent)
            {
                case Intent.DescribeMatter:
                    plan.Say(TextKeys.SituationTopic, TextKeys.TopicReceived, CallFill());
                    plan.Task(PendingTask.ExistingClientMessage, list.ExistingClient?.StaffId);
                    return true;
                case Intent.TellProblem:
                    TellOrAskNeed(); // v1.115: once he told it, what he needs
                    return true;
                case Intent.Urgent when situation.Kind == SituationKind.UrgentWaiting:
                    AskedStatus = true; // waiting for the call: when it comes is what he needs, even twice
                    SaySituation(); // v1.40: no second task: the one made with his receipt is the office's (one bell, one e-mail)
                    return true;
                case Intent.MyStatus:
                    AskedStatus = true;
                    SaySituation();
                    return true;
                case Intent.Other when understanding && !c.IsFallback && situation.Kind is SituationKind.Confirmed or SituationKind.HeldUnpaid:
                    // v1.62 (the owner's chat: «مش هبعت المستندات، هبعتها لما أجي المكتب» was answered «ميعادك متأكد ✅»): words the AI
                    // read that are not a question about his situation are his words to the office: they are kept as a task
                    plan.Say(TextKeys.TopicReceived, Fill: CallFill());
                    plan.Task(PendingTask.ExistingClientMessage, list.ExistingClient?.StaffId);
                    return true;
                case Intent.Greeting or Intent.ConsultationRequest or Intent.Other:
                case Intent.Urgent when situation.BlocksPaidOffer:
                    SaySituation();
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>v1.39: the situation reply (texts 1–4), with his name where it is known.</summary>
        private void SaySituation()
        {
            if (situation.Reply(Salutation.Call(State.Person), plan.Now, booking?.Urgent.CallWithinMinutes ?? UrgentRules.Default.CallWithinMinutes)
                is { } step)
            {
                plan.Say(step.Key, step.Fallback, step.Fill);
                // v1.45 (the owner): «لو حابب تكتب الموضوع…» only to a client who has not told his matter, and once
                if (situation.Kind is SituationKind.Confirmed or SituationKind.UrgentWaiting && !Intake.MatterKnown && !Intake.MatterAsked)
                {
                    plan.Say(TextKeys.SituationAskTopic);
                    Intake.MarkMatterAsked();
                }
            }
        }

        /// <summary>B-14 order: blocked (handled before) ← lawyer direct ← existing client ← colleague / press / vendor ← new client.</summary>
        private ClientType TypeOf() =>
            list.LawyerDirect ? ClientType.LawyerDirect
            : list.ExistingClient is not null ? ClientType.ExistingClient
            : Intake.SenderRole switch
            {
                "lawyer_colleague" => ClientType.Colleague,
                "press" => ClientType.Press,
                "vendor" => ClientType.Vendor,
                _ => ClientType.NewClient,
            };

        /// <summary>
        /// Colleagues, press and vendors (B-14.4): a neutral reply and a task once per request; later
        /// messages wait for the staff member who has the task (no repeated reply, no new task).
        /// </summary>
        private bool AnswerByType()
        {
            var key = Intake.ClientType switch
            {
                ClientType.Colleague => TextKeys.ColleagueReceived,
                ClientType.Press => TextKeys.PressReceived,
                ClientType.Vendor => TextKeys.VendorReceived,
                _ => null,
            };
            if (key is null)
            {
                return false;
            }

            if (Intake.State != IntakeState.HandedToStaff)
            {
                HandToOffice(key, PendingTask.ExternalContact);
            }

            return true;
        }

        private void AnswerTurn()
        {
            if (c is null)
            {
                AnswerMediaOnly();
                return;
            }

            if (Intake.ClientType == ClientType.ExistingClient)
            {
                AnswerExistingClient(c);
                return;
            }

            Answer(c);
            AnswerMediaProblems();
        }

        /// <summary>
        /// B-04. Hazem never confirms that the number is a client and says nothing about a case.
        /// The B-04 reply «وهيرد عليك [المسؤول]» stays off until the panel (owner's decision): the
        /// approved neutral text goes instead, with a task for the staff member in charge.
        /// </summary>
        private void AnswerExistingClient(Classification turnClass)
        {
            switch (turnClass.Intent)
            {
                case Intent.ExistingMatter:
                    plan.Say(TextKeys.ExistingMatter);
                    plan.Task(PendingTask.ExistingClientMessage, list.ExistingClient?.StaffId);
                    Check(Intake.MoveTo(IntakeState.HandedToStaff));
                    break;
                case Intent.Urgent:
                    // An urgent message from a listed client is most likely about their own case
                    // («الجلسة بكرة»): their staff member gets it at once, never the new-client price.
                    plan.Say(TextKeys.ExistingMatter);
                    plan.Task(PendingTask.UrgentRequest, list.ExistingClient?.StaffId);
                    Check(Intake.MoveTo(IntakeState.HandedToStaff));
                    break;
                case var i when IsNewMatter(i):
                    // A new matter under the same person: a new intake on the new-client path.
                    var closed = Intake;
                    Check(closed.MoveTo(IntakeState.Closed));
                    var fresh = Intake.Open(State.Person);
                    Check(fresh.Classify(ClientType.NewClient));
                    fresh.RecordMatter(turnClass.Matter is { } m ? Classification.Code(m) : null,
                        turnClass.Subtype is { } st ? Classification.Code(st) : null);
                    State.ClosedIntakes.Add(closed);
                    State = State with { Intake = fresh };
                    Answer(turnClass);
                    break;
                case Intent.HumanRequest or Intent.RescheduleOrCancel or Intent.ThanksOrClosing or Intent.OffTopic:
                    Answer(turnClass);
                    break;
                case Intent.OfficeInfo:
                    // TASK 06: the address or the hours do not depend on a new matter: answered at once, no offer.
                    AnswerOffice(turnClass.Topic, existingClient: true);
                    break;
                default:
                    if (!Intake.ExistingQuestionAsked)
                    {
                        // asked once only; v1.116: with its two answers as buttons, «📁 أنا موكل حالي» and «خدمات المكتب», while
                        // the first is approved (he never sees the welcome)
                        if (plan.ClientButtonOn)
                        {
                            plan.Ask(TextKeys.ExistingOrNew, new ReplyChoices(InteractivePayload.Buttons,
                            [
                                new ReplyChoice(ServiceRow.Id(ServiceRow.Client), TextKeys.BtnExistingClient),
                                new ReplyChoice(ServiceRow.Id(ServiceRow.Menu), TextKeys.BtnServicesList),
                            ]));
                        }
                        else
                        {
                            plan.Say(TextKeys.ExistingOrNew);
                        }

                        Intake.MarkExistingQuestionAsked();
                    }
                    else
                    {
                        Answer(turnClass);
                    }

                    break;
            }

            AnswerMediaProblems();
        }

        private static bool IsNewMatter(Intent i) =>
            i is Intent.ConsultationRequest or Intent.ServiceByName or Intent.PriceQuestion
                or Intent.LegalQuestion or Intent.DescribeMatter;

        /// <summary>B-02. True when Hazem can carry on (v1.29: any name, or the one extra ask is used up).</summary>
        private bool HandleName(Classification turnClass)
        {
            PersonName? name = null;
            if (turnClass.FullName is { } extracted && PersonName.TryParse(extracted, out var fromAi, minWords: 1)) // v1.29: one name too
            {
                name = fromAi;
            }
            else if ((turnClass.Intent == Intent.ProvideName || turnClass.IsFallback) && NameGuess.TryRead(PlainText(), out var typed))
            {
                // The AI says it is a name but did not extract it, or the AI is down/unsure: a short
                // letters-only message with no everyday words («عايز», «مش», «استشارة»…) is the name.
                name = typed;
            }

            if (name is not null && State.Person.GiveName(name, turnClass.GenderCode))
            {
                return true;
            }

            RememberRequest();
            if (Intake.MayAskNameAgain)
            {
                Check(Intake.AskForName());
                plan.Say(TextKeys.AskNameAgain, TextKeys.WelcomeAskName);
                return false;
            }

            State.Person.ContinueWithoutFullName();
            return true;
        }

        private void Answer(Classification turnClass)
        {
            answering = turnClass;
            // v1.72: what the AI read from the chat changes the answer a case was refused for (a guardian named after «مفيش حد
            // منهم»), as it changes any other answer (v1.60): the case goes on from where it stopped. Only then the closing text.
            // v1.114: the age refusal too (an age corrected to 18 or more), said back first («تمام، عدّلت السن…»).
            if (urfOn && MayBook && ageRefusal?.Case is { } refused && WithUrfFacts(refused) is { State: not (UrfCase.RejectedAge or UrfCase.RejectedGuardian) } again)
            {
                Reopen(refused, again);
                return;
            }

            // v1.84 (TASK 20): a question about one Urfi answer («ينفع ابوها؟») is answered by the case's rules, never the office
            if (AnswerAsked())
            {
                return;
            }

            // v1.20 (B-11.1): after the age refusal, the same marriage gets the closing text (no offer, no price, no
            // buttons), twice at most, then silence. Any other matter goes on below.
            if (ageRefusal is not null && UrfRules.FollowsAgeRefusal(turnClass, ageRefusal))
            {
                if (ageRefusal.ClosingReplies < UrfRules.MaxClosingReplies)
                {
                    plan.Say(ageRefusal.ClosingKey);
                }

                return;
            }

            // v1.72: the ages question waits and the AI read the ages from the chat («منا قولتلك»): they are its answer
            if (urfOn && MayBook && AgesSaidWithRequest())
            {
                return;
            }

            // v1.60: what he said about the Urfi case (the witnesses, her past, her guardian) is kept, and the questions it answers
            // are not asked
            if (Urf is { } running && UrfFactsSaid(turnClass, running))
            {
                return;
            }

            if (AnswerStance(turnClass))
            {
                AnswerAlso(turnClass);
                return;
            }

            // v1.53 (phase 2): with the switch on, words the AI read are answered (the free answer), so only a reading it could
            // not make counts towards the office taking over
            Intake.CountUnclear(turnClass.Intent == Intent.Other && (!understanding || turnClass.IsFallback));
            AnswerIntent(turnClass);
            AnswerAlso(turnClass);
            PaymentDetailsLast();
        }

        /// <summary>
        /// v1.62 (the owner's chat: «هل لازم تحويل؟ مينفعش اجي المكتب وادفع؟» got the InstaPay details first and the answer after
        /// them): with understanding v2 on, where to pay comes after everything else the message asked.
        /// </summary>
        private void PaymentDetailsLast()
        {
            var pay = plan.Steps.FindIndex(s => s.Key == TextKeys.OfficeHowToPay);
            if (!understanding || pay < 0)
            {
                return;
            }

            var last = plan.Steps.FindLastIndex(s => s.Key is TextKeys.OfficeHowToBook or TextKeys.OfficeRefund or TextKeys.OfficePrices
                or TextKeys.OfficeFeePolicy or TextKeys.AboutLawyer or TextKeys.OfficeAddress or TextKeys.OfficeHours
                or TextKeys.OfficePracticeAreas or TextKeys.OfficePrivacy);
            if (last > pay)
            {
                var step = plan.Steps[pay];
                plan.Steps.RemoveAt(pay);
                plan.Steps.Insert(last, step);
            }
        }

        /// <summary>
        /// v1.76 (the owner on «عايز اتجوز عرفي وعايز اعرف فيه امان؟»: «اسأله… قصدك ايه بامان… كلمة واحدة مش هتقدر تحدد»): a
        /// question that can plainly mean two or three things, as the AI read it with the chat, is never guessed nor sent to the
        /// office first: he is asked which one he means («حضرتك قصدك إن…، ولا إن…؟»), once. His answer is read with the chat as any
        /// message; asked last time already, the question goes on as before. The request with it goes on (the Urfi question
        /// waiting, a service he named).
        /// </summary>
        private bool AskWhichMeant(Classification turnClass)
        {
            if (!understanding || turnClass.Intent is not (Intent.LegalQuestion or Intent.Other or Intent.OfficeInfo or Intent.ServiceByName)
                || turnClass.Call?.Answer?.Meanings is not { } meant || situation.RepliedLast(TextKeys.AskWhichMeaning))
            {
                return false;
            }

            var meanings = meant.Select(m => m.Trim()).Where(m => m.Length is > 2 and <= 60 && !m.Any(char.IsDigit))
                .Distinct().Take(3).ToList();
            if (meanings.Count < 2)
            {
                return false;
            }

            plan.Say(TextKeys.AskWhichMeaning, Fill: new Dictionary<string, string> { ["meanings"] = string.Join("، ولا ", meanings) });
            if (paused)
            {
                return true;
            }

            if (urfOn && Urf is { State: UrfCase.Collecting })
            {
                AfterUrf(UrfNext.Ask);
            }
            else if (turnClass is { Intent: Intent.OfficeInfo or Intent.ServiceByName, Service: { } named })
            {
                AnswerService(named);
            }

            return true;
        }

        private void AnswerIntent(Classification turnClass)
        {
            if (AskWhichMeant(turnClass))
            {
                return;
            }

            if (CallAppAtHeldTime(turnClass))
            {
                return;
            }

            switch (turnClass.Intent)
            {
                case Intent.ConsultationRequest:
                    Offer();
                    break;
                case Intent.LegalQuestion when UrfWaitsForTime:
                case Intent.Other when UrfWaitsForTime:
                    // v1.22: a question while the Urfi times are on the screen: the lawyer explains it at that
                    // appointment; no second offer (its buttons would replace the Urfi times).
                    plan.Say(TextKeys.UrfQuestionLater);
                    break;
                case Intent.LegalQuestion when urfOn && Urf is { State: UrfCase.Collecting } && UrfInChat:
                    // v1.46: a question in the middle of the Urfi questions: the lawyer explains it at the appointment, and
                    // the question waiting comes back (never the consultation offer over the Urfi path); v1.52: not when he
                    // said he only asks
                    plan.Say(TextKeys.UrfQuestionLater);
                    if (!paused)
                    {
                        AfterUrf(UrfNext.Ask);
                    }

                    break;
                case Intent.LegalQuestion:
                    plan.Say(TextKeys.LegalQuestion); // B-20, then the offer
                    Offer();
                    break;
                case Intent.OffTopic:
                    plan.Say(TextKeys.OffTopic); // v1.22: no office task, no offer
                    break;
                case Intent.DescribeMatter when Intake.MatterAsked && turnClass.Service == Service.CaseRepresentation:
                    Offer(askTopic: false); // v1.28: his story asks for a case: the case offer, not «وصلت» alone
                    break;
                case Intent.DescribeMatter:
                    // B-25: the client told the topic. After the question: «تمام، وصلت ✅» only.
                    if (Intake.MatterAsked)
                    {
                        // v1.39 (3.6): its three wordings in turn
                        var said = InTurn(situation, TextKeys.TopicReceived, TextKeys.TopicReceived2, TextKeys.TopicReceived3);
                        plan.Say(said, said == TextKeys.TopicReceived ? null : TextKeys.TopicReceived, CallFill());
                    }
                    else
                    {
                        Offer();
                    }

                    break;
                case Intent.ServiceByName:
                    AnswerService(turnClass.Service);
                    break;
                case Intent.Urgent:
                    Urgent();
                    break;
                case Intent.PriceQuestion:
                    AnswerPrice(turnClass.Service);
                    break;
                case Intent.OfficeInfo when turnClass.Topic == InfoTopic.Privacy:
                    AnswerAboutService(TextKeys.OfficePrivacy, null, turnClass.Service); // Hazem answers it himself
                    break;
                case Intent.OfficeInfo when turnClass.Topic == InfoTopic.ServiceDetail:
                    AnswerAboutService(TextKeys.ServiceDetail, PendingTask.ServiceQuestion, turnClass.Service);
                    break;
                case Intent.OfficeInfo when turnClass is { Topic: InfoTopic.ServiceCheck, Service: { } asked }:
                    // v1.41 (TASK 17, part B): «بتعملوا عقود؟» asks about one of the office's own services: that service's
                    // answer, never «هسأل المكتب» (kept for what the office does not list)
                    AnswerService(asked);
                    break;
                case Intent.OfficeInfo:
                    AnswerOffice(turnClass.Topic);
                    break;
                case Intent.ExistingMatter:
                    HandToOffice(TextKeys.ExistingMatter, PendingTask.ExistingClientMessage);
                    break;
                case Intent.HumanRequest when AsksPersonalNumber() && MayOrder:
                    // v1.48 (B-12): «ممكن رقم الأستاذ الشخصي» is no request for a person: the number is not given; the services
                    // or someone from the office, as he picks (the button hands him over, as «عايز أكلم حد» does)
                    plan.Ask(TextKeys.NoPersonalNumber, new ReplyChoices(InteractivePayload.Buttons,
                    [
                        new ReplyChoice(ServiceRow.Id(ServiceRow.Menu), TextKeys.BtnServicesList),
                        new ReplyChoice(ServiceRow.Id(ServiceRow.Human), TextKeys.BtnTalkToOffice),
                    ]), fallback: TextKeys.ConsultationOffer); // never «بلّغت المكتب» here: nobody was told
                    break;
                case Intent.HumanRequest:
                    HandToOffice(TextKeys.HumanRequest, PendingTask.HumanRequested);
                    if (handoffEnabled)
                    {
                        Check(State.Conversation.ClientAskedForStaff()); // B-12: Hazem stays silent from now on
                    }

                    break;
                case Intent.RescheduleOrCancel when MayBook && understanding && plan.CaseSaidOn && urfOn && situation.Kind == SituationKind.None
                                                    && situation.Facts.Last is { } passed
                                                    && (urfOpen?.FirstOrDefault(u => u.State == UrfCase.DocumentsPending)?.Kind
                                                        ?? (urfOpen is not { Count: > 0 } ? UrfCase.KindOf(passed.Service) : null)) is { } againKind:
                    // v1.91 (Ahmed Amin's chat: «كان ليا ميعاد انهارده 10 الصبح وعايز اخد ميعاد تاني» went to the office): his time
                    // passed and his Urfi request is still open with every answer: its free times again, as when it was first done.
                    // v1.99: his Urfi appointment was marked done, so its case is closed: another time is a new Urfi request, from
                    // its first question (not the office)
                    StartUrf(againKind);
                    break;
                case Intent.RescheduleOrCancel when MayBook:
                    work = new ShowExisting(null); // B-15: the client's booking, with «change» and «cancel»
                    break;
                case Intent.RescheduleOrCancel:
                    HandToOffice(TextKeys.RescheduleOrCancel, PendingTask.RescheduleOrCancel);
                    break;
                case Intent.ProvideName when MayOrder:
                    // v1.32: a name told on its own (kept in Respond), after the welcome or an answer: «تحت أمرك، محتاج إيه؟»
                    SayGreeting();
                    break;
                case Intent.Greeting:
                case Intent.ProvideName:
                    SayGreeting();
                    break;
                case Intent.ShowServices:
                    ServicesMenu(); // v1.39: «خدمات»، «عندكم إيه؟»: the list, as the welcome's button
                    break;
                case Intent.TellProblem:
                    TellOrAskNeed(); // v1.39: as the «أحكي مشكلتي» button; v1.115: once he told it, what he needs
                    break;
                case Intent.MyStatus when understanding && plan.CaseSaidOn && situation.Facts.Last is { } passed:
                    // v1.91 (Ahmed Amin's chat: «هو الميعاد كان امتي» after it passed got the welcome): his appointment that passed
                    // is in the facts; the writer answers what he asked from them («كان النهارده الساعة 10:15 ص»).
                    // v1.99 (Ahmed Amin's chat, 2026-11-08: «عايز اعرف ميعاد امتي» was read right, the reviewer refused the answer
                    // twice, and «معلش، ممكن توضّحلي أكتر» went, as if he was not understood): the approved words of that
                    // appointment are the text the writer answers from, and what goes when it is refused («ميعاد حضرتك (…) كان
                    // … وعدّى خلاص»). Not approved: the free answer, as v1.91.
                    if (plan.PastTimeOn)
                    {
                        plan.Say(TextKeys.SituationPast, TextKeys.FreeAnswer, passed.Fill(plan.Now));
                    }
                    else
                    {
                        plan.Say(TextKeys.FreeAnswer, TextKeys.Unclear);
                    }

                    break;
                case Intent.MyStatus:
                    // v1.39: «فاكرني؟» with nothing open (an open item was answered in Respond): his name when he gave one,
                    // else who Hazem is, as before
                    if (ReturningClient.FirstName(State.Person) is { } first)
                    {
                        plan.Say(TextKeys.WelcomeBack, Fill: new Dictionary<string, string> { ["first_name"] = first });
                        Welcome(back: true);
                    }
                    else
                    {
                        AboutHazem();
                    }

                    break;
                case Intent.ThanksOrClosing:
                    plan.Say(TextKeys.Thanks);
                    break;
                case Intent.Other when turnClass is { IsFallback: false, Service: { } meant } && !(urfOn && Urf is { State: UrfCase.Collecting }):
                    AnswerService(meant); // v1.41 (part B): no box fitted, but the AI understood which of the office's services he means
                    break;
                case var _ when urfOn && Urf is { State: UrfCase.Collecting } && UrfInChat:
                    AfterUrf(UrfNext.Ask); // B-11: the question still waiting, again (words without its answer); v1.52: while it is the topic
                    break;
                case Intent.Other when understanding && !turnClass.IsFallback:
                    // v1.53 (phase 2): what no approved text answers is answered in the writer's words, from the facts and
                    // «دليل التعامل», checked by the code; doubtful or the writer off → its approved words (as «unclear»)
                    plan.Say(TextKeys.FreeAnswer, TextKeys.Unclear);
                    break;
                default:
                    if (Intake.UnclearInARow <= 1)
                    {
                        plan.Say(TextKeys.Unclear, TextKeys.ConsultationOffer);
                    }
                    else
                    {
                        HandToOffice(TextKeys.UnclearAgain, PendingTask.UnclearMessage);
                    }

                    break;
            }
        }

        /// <summary>v1.39 (3.6): «تحت أمرك، محتاج إيه؟» and its two other wordings in turn, with his name in them.</summary>
        private void SayGreeting()
        {
            var said = InTurn(situation, TextKeys.Greeting, TextKeys.Greeting2, TextKeys.Greeting3);
            plan.Say(said, said == TextKeys.Greeting ? TextKeys.ConsultationOffer : TextKeys.Greeting, CallFill());
        }

        /// <summary>
        /// v1.46: a question about a service, not a wish for it. «لو هتجوز عرفي هل في خصوصية؟» is answered by Hazem (the
        /// office keeps its clients' secrets); any other detail («بياخد قد ايه؟») reaches the office (a task with his words).
        /// Then the service's path goes on: the Urfi question waiting comes back, or the service named starts.
        /// </summary>
        private void AnswerAboutService(string key, string? task, Service? service)
        {
            // «هسأل المكتب» in place of a text not approved only with its task: never a promise nobody keeps
            plan.Say(key, task is null ? null : TextKeys.ServiceCheck);
            if (task is not null)
            {
                plan.Task(task);
            }

            if (paused)
            {
                return; // v1.52: he only asks: nothing pushed after the answer
            }

            if (urfOn && Urf is { State: UrfCase.Collecting })
            {
                AfterUrf(UrfNext.Ask);
            }
            else if (service is { } named)
            {
                AnswerService(named);
            }
        }

        private void AnswerService(Service? service)
        {
            if (OrderWithFiles(service))
            {
                return;
            }

            switch (service)
            {
                case Service.ConsultationUrgent:
                    Urgent();
                    break;
                case Service.DocumentReview:
                    AskService(TextKeys.DocumentReviewRequest, service.Value, ServiceRow.Review); // B-16 step 1
                    break;
                case Service.ContractDrafting:
                    AskService(TextKeys.ContractDraftingRequest, service.Value, ServiceRow.Drafting);
                    break;
                case Service.FormalNotice:
                    AskService(TextKeys.FormalNoticeRequest, service.Value, ServiceRow.Notice);
                    break;
                case Service.UrfMarriage or Service.UrfDivorce when urfOn && MayBook:
                    StartUrf(service == Service.UrfMarriage ? UrfCase.Marriage : UrfCase.Divorce); // TASK 11: B-11's questions
                    break;
                case Service.UrfMarriage:
                case Service.UrfDivorce:
                    InService(TextKeys.UrfRequest); // without the Urfi texts or the booking: the office takes it
                    break;
                case Service.UrfUnclear:
                    plan.Say(TextKeys.UrfUnclear);
                    Check(Intake.MoveTo(IntakeState.InServiceFlow));
                    break;
                case Service.UrfProof:
                    plan.Say(TextKeys.UrfProof); // B-11: the only exception to B-20, then the offer
                    Offer();
                    break;
                case Service.WrittenOpinion:
                    plan.Say(TextKeys.WrittenOpinion); // B-17, then the offer
                    Offer();
                    break;
                default:
                    Offer(); // consultations, case representation (priced after it) or unknown
                    break;
            }
        }

        /// <summary>
        /// TASK 06 (B-20, 1.17): a question about the office, answered from its approved text filled from the panel (the address,
        /// the week, the payment details, the price list), then the offer. A detail not written in the panel yet never leaves
        /// half a message: the offer alone, and the office gets a task to write it. A listed client (B-04) gets the answer
        /// without the offer, or the neutral reply and their staff member when there is nothing to answer with.
        /// </summary>
        private void AnswerOffice(InfoTopic? topic, bool existingClient = false)
        {
            // v1.94 (the v1.93 replay: «هو انا بكلم حد حقيقي دلوقتي؟» under the ages question got who Hazem is with the welcome's
            // buttons, and the ages question never came back): a question about Hazem or the office in the middle of the Urfi
            // questions is answered as any other question there: its answer, then the question waiting (nothing sold after it).
            // Switch off: as v1.81.
            if (plan.CaseSaidOn && urfOn && Urf is { State: UrfCase.Collecting } && UrfInChat)
            {
                if (topic == InfoTopic.Assistant)
                {
                    plan.Say(TextKeys.AboutHazem);
                }
                else if (topic == InfoTopic.ServiceCheck)
                {
                    plan.Say(TextKeys.ServiceCheck);
                    plan.Task(PendingTask.ServiceQuestion);
                }
                else if (OfficeText(topic) is var (said, needed))
                {
                    if (needed.All(n => office?.GetValueOrDefault(n) is { Length: > 0 }))
                    {
                        plan.Say(said, Fill: office);
                    }
                    else
                    {
                        plan.Task(PendingTask.OfficeInfoMissing);
                    }
                }

                if (!paused)
                {
                    AfterUrf(UrfNext.Ask);
                }

                return;
            }

            // v1.22: who Hazem is (alone), and whether the office does one specific thing (the office answers: a task,
            // never a guess). Neither depends on a matter, so no offer after them.
            if (topic == InfoTopic.Assistant)
            {
                AboutHazem();
                return;
            }

            if (topic == InfoTopic.ServiceCheck)
            {
                plan.Say(TextKeys.ServiceCheck);
                plan.Task(PendingTask.ServiceQuestion);
                return;
            }

            var answer = OfficeText(topic);
            var answered = false;
            if (answer is var (key, needs))
            {
                if (needs.All(n => office?.GetValueOrDefault(n) is { Length: > 0 }))
                {
                    plan.Say(key, Fill: office);
                    answered = true;
                }
                else
                {
                    plan.Task(PendingTask.OfficeInfoMissing);
                }
            }

            // TASK 18 (3.3): his question answered is the whole reply while a booking step is on the screen or the offer was
            // just said; otherwise the offer follows the answer, as B-20 says.
            // v1.60 (the owner's chats: the consultation price after «اي الفروع بتاعتكم»): with understanding v2 on, a question that
            // only asks about the office (where, when, what it does, who the lawyer is, privacy) is answered and nothing is sold
            // after it; he asks the next thing, or the greeting's choices are still there
            var onlyAsked = understanding && topic is InfoTopic.Address or InfoTopic.Hours or InfoTopic.PracticeAreas or InfoTopic.Lawyer or InfoTopic.Privacy;
            if (!existingClient && !(answered && (OfferWouldStack || onlyAsked)))
            {
                Offer(askTopic: false);
            }
            else if (!answered)
            {
                plan.Say(TextKeys.ExistingMatter);
                plan.Task(PendingTask.ExistingClientMessage, list.ExistingClient?.StaffId);
            }
        }

        /// <summary>The approved answer to a question about the office, and the details of «بيانات المكتب» it needs.</summary>
        private static (string Key, string[] Needs)? OfficeText(InfoTopic? topic) => topic switch
        {
            InfoTopic.Address => (TextKeys.OfficeAddress, ["address"]), // v1.51: the map is an extra (its line goes without it)
            InfoTopic.Hours => (TextKeys.OfficeHours, ["hours"]),
            InfoTopic.HowToBook => (TextKeys.OfficeHowToBook, []),
            InfoTopic.HowToPay => (TextKeys.OfficeHowToPay, ["instapay", "wallet"]),
            InfoTopic.Refund => (TextKeys.OfficeRefund, []),
            InfoTopic.Prices => (TextKeys.OfficePrices, []),
            InfoTopic.FeePolicy => (TextKeys.OfficeFeePolicy, []),
            InfoTopic.PracticeAreas => (TextKeys.OfficePracticeAreas, []),
            InfoTopic.Lawyer => (TextKeys.AboutLawyer, []), // v1.22: the owner's words, shortened (B-21)
            InfoTopic.Privacy => (TextKeys.OfficePrivacy, []), // v1.46
            _ => null, // mode: the offer itself says both ways and their prices
        };

        /// <summary>
        /// v1.52 (phase 1): the office's other questions in the same message («العنوان ايه، ومين الأستاذ سعد، وهو اللي هيديني
        /// الاستشارة؟»), each with its own approved answer after the main one; one the panel has no detail for is left out.
        /// </summary>
        private void AnswerAlso(Classification turnClass)
        {
            if (!understanding)
            {
                return;
            }

            foreach (var topic in UnderstandingV2.AlsoAsked(turnClass.Call?.Answer, turnClass.Topic))
            {
                if (OfficeText(topic) is var (key, needs) && plan.Steps.All(st => st.Key != key)
                    && needs.All(n => office?.GetValueOrDefault(n) is { Length: > 0 }))
                {
                    plan.Say(key, Fill: office);
                }
            }
        }

        /// <summary>
        /// v1.52 (phase 1): where he stands, read with the whole chat. «بسأل بس» / «مش عايز» / «غالي» / words for someone next to
        /// him are answered as such, never with the service's next question or the offer again; a real question, an urgent
        /// matter or a person asked for goes on as usual (with nothing pushed after it). True when the turn was answered here.
        /// </summary>
        private bool AnswerStance(Classification turnClass)
        {
            var stance = understanding ? UnderstandingV2.StanceOf(turnClass.Call?.Answer) : Stance.None;
            paused = stance != Stance.None;
            if (!paused || turnClass.Intent is Intent.Urgent or Intent.HumanRequest or Intent.ExistingMatter or Intent.RescheduleOrCancel
                    or Intent.MyStatus or Intent.Abusive)
            {
                return false;
            }

            switch (stance)
            {
                case Stance.PriceObjection:
                    // the owner (2026-11-04): understanding, the value from the facts, the cheaper way, no discount, no task;
                    // the second time only «تحت أمرك»
                    plan.Say(situation.RepliedRecently(TextKeys.PriceObjection) ? TextKeys.NoPressure : TextKeys.PriceObjection, TextKeys.NoPressure);
                    return true;
                case Stance.NotForHazem when turnClass.Intent is Intent.Other or Intent.Greeting && !situation.RepliedRecently(TextKeys.NoPressure):
                case Stance.JustAsking or Stance.Declines when turnClass.Intent is not (Intent.OfficeInfo or Intent.LegalQuestion
                    or Intent.PriceQuestion):
                    if (!situation.RepliedRecently(TextKeys.NoPressure))
                    {
                        plan.Say(TextKeys.NoPressure);
                        return true;
                    }

                    // v1.56: «تحت أمرك» was said a moment ago; the message is answered as what it is (a thanks, a word of his),
                    // never with silence (the sweep: «خلاص هفكر وارجعلك» got nothing). Nothing is pushed (paused).
                    return false;
                default:
                    return false; // his question is answered below, with nothing pushed after it
            }
        }

        /// <summary>v1.52: the Urfi questions are the chat's topic now (one of them was Hazem's last answer).</summary>
        private bool UrfInChat => !understanding || situation.Facts.LastReplyKeys.Any(k => UrfStepOf(k) is not null
            || k is TextKeys.UrfStepAgain or TextKeys.UrfAgesAgain);

        private static string? UrfStepOf(string key) => key switch
        {
            TextKeys.UrfAskAges => UrfStep.Ages,
            TextKeys.UrfAskWifePast => UrfStep.WifePast,
            TextKeys.UrfAskGuardian => UrfStep.Guardian,
            TextKeys.UrfAskWitnesses => UrfStep.Witnesses,
            TextKeys.UrfAskCopy => UrfStep.HasCopy,
            TextKeys.UrfAskAgreed => UrfStep.Agreed,
            TextKeys.UrfAskChildren => UrfStep.Children,
            _ => null,
        };

        private void AnswerPrice(Service? service)
        {
            var key = service switch
            {
                Service.ConsultationUrgent => TextKeys.UrgentPrice,
                Service.DocumentReview => TextKeys.PriceDocumentReview,
                Service.ContractDrafting => TextKeys.PriceContractDrafting,
                Service.FormalNotice => TextKeys.PriceFormalNotice,
                Service.UrfMarriage or Service.UrfDivorce or Service.UrfUnclear => TextKeys.PriceUrf,
                Service.WrittenOpinion => TextKeys.WrittenOpinion,
                Service.CaseRepresentation => TextKeys.PriceCaseRepresentation, // never a number (B-23)
                _ => null, // consultations: the offer itself has the prices
            };

            // v1.45 (TASK 18 §3.3): the urgent call's or the Urfi contract's price with its own start button, never the general
            // consultation's two buttons under it (they do not fit what he asked about)
            var row = service switch
            {
                Service.ConsultationUrgent when urgentOn => ServiceRow.Urgent,
                Service.UrfMarriage or Service.UrfDivorce or Service.UrfUnclear when urfOn => ServiceRow.Urf,
                Service.DocumentReview => ServiceRow.Review, // v1.45: a written service's price starts that service, not a consultation
                Service.ContractDrafting => ServiceRow.Drafting,
                Service.FormalNotice => ServiceRow.Notice,
                _ => null,
            };
            // v1.88 (the v1.87 replay: «بكام؟» under the guardian question got «ابدأ الطلب» and the question never came back): the
            // Urfi price asked while its questions are open is answered as any other question there, the question waiting comes
            // back (no start button: the request is open). Switch off: as v1.81.
            if (key == TextKeys.PriceUrf && plan.CaseSaidOn && urfOn && Urf is { State: UrfCase.Collecting })
            {
                plan.Say(key, TextKeys.ConsultationOffer);
                if (!paused)
                {
                    AfterUrf(UrfNext.Ask);
                }

                return;
            }

            if (key is not null && row is not null && servicesOn && MayOrder && !situation.BlocksPaidOffer)
            {
                plan.Ask(key, new ReplyChoices(InteractivePayload.Buttons, [new ReplyChoice(ServiceRow.Id(row), TextKeys.BtnStartOrder)]),
                    fallback: TextKeys.ConsultationOffer);
                return;
            }

            if (key is not null)
            {
                plan.Say(key, TextKeys.ConsultationOffer);
            }

            Offer();
        }

        /// <summary>
        /// B-09 first sentence and, by the owner's decision, the offer (never the topic question).
        /// TASK 08: the first sentence, then today's free times (B-09.2).
        /// v1.33 (B-09): the first sentence, then the first free moment held at once and where to pay (no times).
        /// v1.35 (B-09, B-02): the name first when it is not known, as for any booking; the hold and the payment follow it.
        /// </summary>
        private void Urgent()
        {
            if (situation.BlocksPaidOffer)
            {
                SaySituation(); // v1.39 (the forbidden rule 1): never a second paid call or a payment while one is held or paid
                return;
            }

            plan.Say(TextKeys.UrgentPrice);
            if (MayBook && urgentOn)
            {
                // v1.38: the office's urgent task (its bell and e-mail) waits for the receipt (SayUrgentPaid): a client who
                // only pressed «عاجلة» and never paid is no urgent work for the office.
                Check(Intake.MoveTo(IntakeState.OfferSent));
                if (!State.Person.NameSettled)
                {
                    AskNameFor(UrgentPick);
                    return;
                }

                work = ContinuePick(UrgentPick); // v1.37: his number first, if his WhatsApp hides it
                return;
            }

            plan.Task(PendingTask.UrgentRequest); // the 1.32 paths: the office takes the urgent request at once, as before
            if (MayBook)
            {
                work = new OfferTimes(BookingService.Urgent, null, TextKeys.BookingChooseSlot, null);
                Check(Intake.MoveTo(IntakeState.OfferSent));
                return;
            }

            Offer(askTopic: false);
        }

        /// <summary>
        /// The consultation offer. B-25: when the topic is still unknown, the one optional question
        /// follows it in the same answer — once per request, never on the urgent path.
        /// TASK 08: with buttons for the kind of consultation, or the free times when the kind is known.
        /// </summary>
        /// <summary>
        /// v1.47 (B-32, the owner: «اي الحل العام»): a client who already chose the kind (his times are on the screen, or where
        /// the lawyer calls him) never gets the consultation offer again for words that answered none of it. The step waiting
        /// comes back instead, with «علشان نكمّل الحجز…» (its buttons or its times again); the next time the office takes it.
        /// </summary>
        public void KeepTheStep()
        {
            if (paused)
            {
                return; // v1.52: no step pushed back at him
            }

            var waiting = situation.Facts.Waiting?.Select(c => BookingChoice.Parse(c.Id)).FirstOrDefault(p => p is { Kind: 's' or 'n' or 'v' });
            if (waiting is null || booking is null || work is not null
                || !plan.Steps.Any(s => IsOffer(s.Key)))
            {
                return;
            }

            plan.Steps.RemoveAll(s => IsOffer(s.Key));
            var next = waiting.Kind == 'v' ? (BookingWork)new AskCallApp() : new OfferTimes(waiting.Service!, null, TextKeys.BookingChooseSlot, null, App: waiting.App);
            // v1.90 (the same gap as v1.89 for the Urfi questions): his question under the times WAS answered in this reply («هو
            // الأستاذ هيقدر يرفع قضية نفقة؟»), so the step comes back as it is: never «علشان نكمّل الحجز…», never counted as a
            // repeat (a second question is not the office's). Only words that answered nothing keep v1.47. Switch off: as v1.81.
            if (plan.CaseSaidOn && plan.Steps.Any(s => Answers(s.Key)))
            {
                work = next;
                return;
            }

            if (situation.RepliedLast(TextKeys.BookingStepAgain) || situation.RepliedLast(TextKeys.BookingCallAgain))
            {
                HandToOffice(TextKeys.UnclearAgain, PendingTask.UnclearMessage);
                return;
            }

            // v1.122 (Moaz, 2026-12-16: «اختار من اللي تحت 👇 أو اكتبلي اليوم والساعة» over the call buttons, then «فين المواعيد»):
            // under the call question, its own words: the times show once he picks how he is called
            plan.Say(waiting.Kind == 'v' && plan.CallAgainOn
                ? TextKeys.BookingCallAgain : TextKeys.BookingStepAgain);
            work = next;
        }

        /// <summary>v1.90: a step of the reply that answers what he said (not a greeting, not «مش واضح»).</summary>
        private static bool Answers(string key) =>
            !IsGreeting(key) && key is not (TextKeys.Unclear or TextKeys.UnclearAgain or TextKeys.BookingStepAgain or TextKeys.BookingCallAgain
                or TextKeys.HandoffWaiting);

        private void Offer(bool askTopic = true)
        {
            if (paused)
            {
                return; // v1.52: he only asks, or does not want it: his question answered, no offer pushed after it
            }

            if (UrfWaitsForTime)
            {
                return; // v1.22: the Urfi times are waiting for a pick; a consultation offer would replace them
            }

            if (situation.BlocksPaidOffer)
            {
                // v1.39 (TASK 16, the forbidden rule 1): a consultation held, paid or waiting for its call: what he has, never
                // a new paid offer (the price he asked, the address… were said before this)
                SaySituation();
                return;
            }

            var known = MayBook ? KindAsked() : null;
            // v1.28: a client who wants a case filed (the AI's service, from his words or his story) hears that the lawyer
            // listens first and sets the fees, and that the consultation counts towards them. A price question keeps its own.
            var offer = answering is { Service: Service.CaseRepresentation, Intent: not Intent.PriceQuestion }
                ? TextKeys.CaseOffer
                : TextKeys.ConsultationOffer;
            if (MayBook && known is null)
            {
                List<ReplyChoice> choices =
                [
                    new ReplyChoice(BookingChoice.Mode(BookingService.PhoneVideo), TextKeys.BtnBookPhoneVideo),
                    new ReplyChoice(BookingChoice.Mode(BookingService.Office), TextKeys.BtnBookOffice),
                ];
                // v1.49 (the owner): the urgent call is a third button wherever it is on, and its line is said once a day
                if (urgentOn && servicesOn && MayOrder && plan.UrgentButtonOn)
                {
                    choices.Add(new ReplyChoice(ServiceRow.Id(ServiceRow.Urgent), TextKeys.BtnBookUrgent));
                }

                var (key, fill) = offer == TextKeys.ConsultationOffer ? UrgentLine() : (offer, null);
                plan.Ask(key, new ReplyChoices(InteractivePayload.Buttons, choices), Fill: fill, fallback: TextKeys.ConsultationOffer);
            }
            else
            {
                plan.Say(offer, TextKeys.ConsultationOffer);
            }

            // v1.45 (TASK 18, the owner): never a separate «قولّي الموضوع» with a booking step (the offer's buttons, the times)
            if (askTopic && !Intake.MatterKnown && !Intake.MatterAsked && !MayBook)
            {
                plan.Say(TextKeys.AskTopic);
                Intake.MarkMatterAsked();
            }

            if (known is not null)
            {
                // 1.25 (B-23): a phone or video consultation first asks where the lawyer calls.
                work = known == BookingService.PhoneVideo ? new AskCallApp() : new OfferTimes(known, null, TextKeys.BookingChooseSlot, null);
            }

            Check(Intake.MoveTo(IntakeState.OfferSent));
        }

        /// <summary>
        /// v1.30 (B-01.3): «اختار الخدمة… أو احكيلي الموضوع» with the office's services as a list. The two consultations are the
        /// booking's own buttons (their times follow); the others start their flow without the AI (<see cref="ServiceRow"/>).
        /// Without the booking the consultations ask the consultation offer; a sender who cannot order gets the offer alone.
        /// </summary>
        private void ServicesMenu()
        {
            if (!MayOrder)
            {
                Offer();
                return;
            }

            // The price under every row (the owner: the client knows it before he picks); the urgent one first.
            List<ReplyChoice> rows = [new(ServiceRow.Id(ServiceRow.Urgent), TextKeys.RowUrgent, DescriptionKey: TextKeys.RowUrgentDesc)];
            rows.AddRange(MayBook
                ?
                [
                    new(BookingChoice.Mode(BookingService.PhoneVideo), TextKeys.RowConsultPhone, DescriptionKey: TextKeys.RowConsultPhoneDesc),
                    new(BookingChoice.Mode(BookingService.Office), TextKeys.RowConsultOffice, DescriptionKey: TextKeys.RowConsultOfficeDesc),
                ]
                : [new(ServiceRow.Id(ServiceRow.Consult), TextKeys.RowConsultPhone, DescriptionKey: TextKeys.RowConsultPhoneDesc)]);
            rows.AddRange(
            [
                new(ServiceRow.Id(ServiceRow.Case), TextKeys.RowCase, DescriptionKey: TextKeys.RowCaseDesc),
                new(ServiceRow.Id(ServiceRow.Review), TextKeys.RowReview, DescriptionKey: TextKeys.RowReviewDesc),
                new(ServiceRow.Id(ServiceRow.Drafting), TextKeys.RowDrafting, DescriptionKey: TextKeys.RowDraftingDesc),
                new(ServiceRow.Id(ServiceRow.Notice), TextKeys.RowNotice, DescriptionKey: TextKeys.RowNoticeDesc),
                new(ServiceRow.Id(ServiceRow.Opinion), TextKeys.RowOpinion, DescriptionKey: TextKeys.RowOpinionDesc),
                new(ServiceRow.Id(ServiceRow.Urf), TextKeys.RowUrf, DescriptionKey: TextKeys.RowUrfDesc),
                new(ServiceRow.Id(ServiceRow.Tell), TextKeys.RowTell),
            ]);
            plan.Ask(TextKeys.ServicesMenu, new ReplyChoices(InteractivePayload.List, rows, TextKeys.BtnServicesList),
                fallback: TextKeys.ConsultationOffer);
            Check(Intake.MoveTo(IntakeState.OfferSent));
        }

        /// <summary>
        /// v1.49 (the owner): the consultation offer with the urgent call's line, once a day: «خلال دقايق لو فاضي» while the
        /// panel's hours are open, «أول ما مواعيد العمل تبدأ الساعة …» before a morning opening; the plain offer otherwise.
        /// </summary>
        private (string Key, Dictionary<string, string>? Fill) UrgentLine()
        {
            if (!urgentOn || situation.Facts.UrgentOffered || plan.HoursNow is not { } hours)
            {
                return (TextKeys.ConsultationOffer, null);
            }

            if (hours.Open)
            {
                return (TextKeys.ConsultationOfferUrgentDay, null);
            }

            if (plan.UrgentNightOn && hours.Opens is { } opens && TimeZoneInfo.ConvertTime(opens, BookingDesk.Zone) is { Hour: < 12 } local)
            {
                return (TextKeys.ConsultationOfferUrgentNight, new Dictionary<string, string> { ["opens"] = $"{local.Hour}:{local.Minute:00}" });
            }

            return (TextKeys.ConsultationOffer, null); // a day off, or opening after noon: no «الصبح» to promise
        }

        /// <summary>
        /// The kind of consultation the client already named (by service or by phone / office). TASK 18 (3.3): only when he
        /// asks to book and his own words name the kind; a question («بالتليفون مدتها قد إيه؟») or a kind the AI guessed from
        /// «استشارة» alone starts no booking step (he picks it from the offer's two buttons).
        /// </summary>
        private BookingService? KindAsked() => answering is { Intent: Intent.ConsultationRequest or Intent.ServiceByName } && WordsNameKind()
            ? answering switch
            {
                { Service: Service.ConsultationOffice } or { Mode: ConsultationMode.Office } => BookingService.Office,
                { Service: Service.ConsultationPhoneVideo } or { Mode: ConsultationMode.PhoneVideo } => BookingService.PhoneVideo,
                _ => null,
            }
            : null;

        private static readonly string[] KindWords =
            ["تليفون", "تلفون", "تيلفون", "فون", "مكالم", "فيديو", "واتس", "فيس تايم", "فيستايم", "مكتب", "مقابل", "اجي", "أجي", "آجي",
             "اقابل", "أقابل", "حضوري", "phone", "call", "video", "office", "visit"];

        /// <summary>
        /// v1.48: his words ask for the lawyer's own number («رقم الأستاذ»، «رقمه الشخصي»): not a request for a person. The office's
        /// number («رقم المكتب») is one: it goes to the office as before. His own number, masked by AiInput, never counts.
        /// </summary>
        private bool AsksPersonalNumber()
        {
            if (AiInput.Build(turn)?.Replace(AiInput.PhoneMask, "", StringComparison.Ordinal) is not { } words
                || !(words.Contains("رقم", StringComparison.Ordinal) || words.Contains("نمر", StringComparison.Ordinal)))
            {
                return false;
            }

            return !words.Contains("المكتب", StringComparison.Ordinal)
                   && LawyerWords.Any(w => words.Contains(w, StringComparison.Ordinal));
        }

        private static readonly string[] LawyerWords =
            ["الاستاذ", "الأستاذ", "استاذ", "أستاذ", "المستشار", "مستشار", "سعد", "المحامي", "الشخصي", "رقمه", "بتاعه", "موبايله", "تليفونه"];

        private bool WordsNameKind() =>
            AiInput.Build(turn) is { } words && KindWords.Any(w => words.Contains(w, StringComparison.OrdinalIgnoreCase));

        // ---------- TASK 08: the booking (B-08, B-09, B-15, B-22) ----------

        public async Task RunBookingAsync(BookingDesk desk, HazemSettings settings, CancellationToken ct)
        {
            // Null only for a reminder's button with the booking from WhatsApp off (TASK 12): those two need no booking settings.
            var b = booking!;
            switch (work)
            {
                case AttendIt x:
                    await AttendAsync(desk, x.Id, x.At, ct);
                    return;
                case ReminderChange when booking is null:
                    // Hazem cannot move or cancel without the booking: the office does it (as before TASK 08).
                    HandToOffice(TextKeys.RescheduleOrCancel, PendingTask.RescheduleOrCancel);
                    return;
                case ReminderChange x:
                    await ShowExistingAsync(desk, x.Id, ct); // «تحب تغيّر الميعاد ولا تلغيه؟»: B-15 and B-22 as they are
                    return;
            }

            switch (work)
            {
                case AskCallApp:
                    AskApp(b);
                    break;
                case OfferTimes o:
                    await OfferTimesAsync(desk, b, settings, o.Service, o.After ?? plan.Now, o.IntroKey, o.Moving, ct, o.Fill, o.App);
                    break;
                case UrgentHold:
                    await UrgentHoldAsync(desk, b, settings, ct);
                    break;
                case PickTime p:
                    await PickAsync(desk, b, settings, p.Service, p.At, ct, p.App);
                    break;
                case ShowExisting s:
                    await ShowExistingAsync(desk, s.Id, ct);
                    break;
                case CallAppChange x:
                    // v1.79: the call he wants at his held or paid time is another one than booked: the office changes it (a change
                    // after the time is held is the office's, v1.62), said back in his words; the same one: his time as before
                    if (await desk.UpcomingForAsync(State.Person.Id, plan.Now, ct) is { IsOpen: true } held
                        && (held.Service != BookingService.PhoneVideo.Code || (held.CallApp ?? CallApp.WhatsApp) != x.App))
                    {
                        plan.Say(TextKeys.ServiceCheck);
                        plan.Task(PendingTask.RescheduleOrCancel);
                    }
                    else
                    {
                        await ShowExistingAsync(desk, null, ct);
                    }

                    break;
                case StartChange s:
                    await StartChangeAsync(desk, b, settings, s.Id, ct);
                    break;
                case ChangeTo t:
                    await ChangeToAsync(desk, b, settings, t.Id, t.At, ct);
                    break;
                case MoreChanges m when await OwnAsync(desk, m.Id, ct) is { State: AppointmentInfo.Confirmed } a:
                    await OfferTimesAsync(desk, b, settings, ServiceOf(a), m.After, TextKeys.BookingChooseSlot, a.Id, ct);
                    break;
                case MoreChanges:
                    await ShowExistingAsync(desk, null, ct);
                    break;
                case CancelIt x:
                    await CancelAsync(desk, x.Id, ct);
                    break;
                case RefundIt r when await OwnAsync(desk, r.Id, ct) is { State: AppointmentInfo.CancelledByOffice } a
                                     && await desk.RequestRefundAsync(a.Id, "office_cancelled", ct) is not null:
                    // B-22: the office cancelled and the client chose the refund. The amount is what came
                    // (or what was due, before the review); the office transfers it (P2).
                    plan.Say(TextKeys.BookingRefundRequested);
                    plan.Task(PendingTask.Refund);
                    break;
                case RefundIt r when await OwnAsync(desk, r.Id, ct) is { State: AppointmentInfo.CancelledByOffice } a
                                     && await desk.PaymentAsync(a.Id, ct) is { State: PaymentInfo.RefundRequested or PaymentInfo.Refunded }:
                    plan.Say(TextKeys.BookingRefundRequested); // pressed twice: already with the office
                    break;
                case RefundIt:
                    await ShowExistingAsync(desk, null, ct);
                    break;
                case Receipted r:
                    await ReceiptedAsync(desk, b, settings, r.Outcome, ct);
                    break;
            }
        }

        /// <summary>
        /// B-05 (1.13): what the receipt did. Confirmed → the confirmation (the payment is never said to be
        /// confirmed). A new receipt for a confirmed booking → «استلمنا». The hold had run out and its time is
        /// taken → the nearest times, and the receipt pays for the one he picks.
        /// </summary>
        private async Task ReceiptedAsync(BookingDesk desk, BookingSettings b, HazemSettings settings, ReceiptOutcome outcome, CancellationToken ct)
        {
            var a = outcome.AppointmentId is { } id ? await OwnAsync(desk, id, ct) : null;
            if (a is null)
            {
                plan.Say(TextKeys.ProofReceivedAgain);
                return;
            }

            if (urgentOn && ServiceOf(a).IsUrgent)
            {
                // v1.33 (B-09): the call set at the first free moment from the receipt (the same receipt again: as it is now).
                if (outcome is { Status: ReceiptStatus.Confirmed or ReceiptStatus.ConfirmedLate, Retimed: true }
                    || outcome.Status == ReceiptStatus.Exists && a.State == AppointmentInfo.Confirmed
                                                              && await desk.PaymentAsync(a.Id, ct) is not { State: PaymentInfo.Verified })
                {
                    SayUrgentPaid(a, b, await LaterAsync(desk, a, ct));
                    return;
                }

                if (outcome.Status == ReceiptStatus.LateTaken)
                {
                    // No free moment within the horizon: the receipt is kept and the office calls (never a list of times).
                    plan.Say(TextKeys.BookingNoSlots);
                    plan.Task(PendingTask.BookingUnavailable);
                    return;
                }
            }

            switch (outcome.Status)
            {
                case ReceiptStatus.Exists when a.State == AppointmentInfo.Confirmed
                                               && await desk.PaymentAsync(a.Id, ct) is { State: PaymentInfo.Verified }:
                    plan.Say(TextKeys.ProofReceivedAgain); // 1.25: already confirmed after the review, not «waiting» again
                    break;
                case ReceiptStatus.Confirmed or ReceiptStatus.ConfirmedLate:
                case ReceiptStatus.Exists when a.State == AppointmentInfo.Confirmed:
                    plan.Say(TextKeys.BookingPaid, Fill: Describe(a));
                    if (Urf is { State: UrfCase.Booked } u && u.AppointmentId == a.Id)
                    {
                        // B-11 (1.15): now the documents (an image before the receipt would have been taken as the receipt).
                        // v1.119: the paper of the wife's past is never asked for here; it is brought to the office on the day.
                        plan.Say(TextKeys.UrfSendDocuments, Fill: new Dictionary<string, string> { ["documents"] = u.ToSend() });
                        if (UrfCase.Paper(u.WifePast) is { } paper)
                        {
                            plan.Say(TextKeys.UrfPaperAtOffice, Fill: new Dictionary<string, string> { ["paper"] = paper });
                        }
                    }

                    break;
                case ReceiptStatus.LateTaken:
                    await OfferTimesAsync(desk, b, settings, ServiceOf(a), plan.Now, TextKeys.BookingHoldLate, null, ct, Describe(a), a.CallApp);
                    break;
                default:
                    plan.Say(TextKeys.ProofReceivedAgain);
                    break;
            }
        }

        /// <summary>
        /// B-08.2 / B-09.2: the first free times as a list, and «مواعيد تانية». No calendar → nothing is
        /// offered (B-24) and the office gets a task. Urgent with nothing today → tomorrow (B-09.4).
        /// </summary>
        private async Task OfferTimesAsync(BookingDesk desk, BookingSettings b, HazemSettings settings, BookingService service,
            DateTimeOffset after, string introKey, Guid? moving, CancellationToken ct, IReadOnlyDictionary<string, string>? fill = null,
            string? app = null)
        {
            var now = plan.Now;
            // v1.70 (Ahmed Amin's chat: «ايه شروط العرفي» after he booked and paid got the Urfi times again): a new list is
            // never sent for a service he already has a confirmed time for (his receipt came). What else this turn says goes as
            // it is; said alone, he hears his time with «تغيير / إلغاء». Moving a time (moving) is not a new booking, and a hold
            // still waiting for its receipt is changed by picking another time from a new list (B-08), so it gets one.
            if (moving is null && await desk.UpcomingForAsync(State.Person.Id, now, ct) is { State: AppointmentInfo.Confirmed } live
                && live.Service == service.Code && live.Start > now)
            {
                if (plan.Steps.Count == 0)
                {
                    await ShowExistingAsync(desk, live.Id, ct);
                }

                return;
            }

            var count = b.Rules.OfferCount;
            var today = BookingDesk.Today(now);
            var found = await desk.FindAsync(b, settings, service, now, after, service.IsUrgent ? today : null, count, moving, ct);
            if (!found.CalendarAvailable)
            {
                plan.Say(TextKeys.BookingUnavailable);
                plan.Task(PendingTask.BookingUnavailable);
                return;
            }

            var slots = found.Slots;
            if (service.IsUrgent && slots.Count == 0 && after <= now)
            {
                slots = (await desk.FindAsync(b, settings, service, now, now, today.AddDays(1), count, moving, ct)).Slots;
                introKey = TextKeys.BookingUrgentNoneToday;
            }

            if (slots.Count == 0)
            {
                plan.Say(TextKeys.BookingNoSlots);
                plan.Task(PendingTask.BookingUnavailable);
                return;
            }

            var rows = slots.Select(s => new ReplyChoice(
                moving is { } m ? BookingChoice.MoveTo(m, s.Start) : BookingChoice.Pick(service, s.Start, app),
                Title: BookingWords.Row(s.Start, now))).ToList();
            if (slots.Count == count && !service.IsUrgent)
            {
                var last = slots[^1].Start;
                rows.Add(new ReplyChoice(moving is { } m ? BookingChoice.MoreMoves(m, last) : BookingChoice.More(service, last, app), TextKeys.BtnMoreSlots));
            }

            plan.Ask(introKey, new ReplyChoices(InteractivePayload.List, rows, TextKeys.BtnSlotsList), Fill: fill);
        }

        /// <summary>1.25 (B-23): «تحب المكالمة تبقى على إيه؟» — Google Meet only once «بيانات المكتب» has its link.</summary>
        private void AskApp(BookingSettings b)
        {
            List<ReplyChoice> apps =
            [
                new(BookingChoice.Call(CallApp.WhatsApp), TextKeys.BtnAppWhatsApp),
                new(BookingChoice.Call(CallApp.FaceTime), TextKeys.BtnAppFaceTime),
            ];
            // v1.49 (the owner): a normal phone call from the office's number, for an Egyptian number (an international call is
            // the office's cost) or a hidden one (his number is asked at the booking, as for WhatsApp)
            var phone = plan.PhoneCallOn && (!turn.WaId.All(char.IsAsciiDigit) || turn.WaId.StartsWith("20", StringComparison.Ordinal));
            if (phone)
            {
                apps.Add(new(BookingChoice.Call(CallApp.Phone), TextKeys.BtnAppPhone));
            }

            if (b.Office.MeetLink.Trim().Length > 0)
            {
                apps.Add(new(BookingChoice.Call(CallApp.Meet), TextKeys.BtnAppMeet));
            }

            // WhatsApp's buttons are three at most: four apps go as a list
            plan.Ask(phone ? TextKeys.AskCallAppPhone : TextKeys.AskCallApp,
                apps.Count <= 3 ? new ReplyChoices(InteractivePayload.Buttons, apps) : new ReplyChoices(InteractivePayload.List, apps, TextKeys.BtnAppsList),
                fallback: TextKeys.AskCallApp);
        }

        /// <summary>
        /// B-08.3 (1.13): the time is held until the receipt (or confirmed at once when a receipt he already
        /// sent pays for it), or why not.
        /// </summary>
        private async Task PickAsync(BookingDesk desk, BookingSettings b, HazemSettings settings, BookingService service, DateTimeOffset at,
            CancellationToken ct, string? app = null)
        {
            // 1.25 (B-23): a call is WhatsApp unless the client picked another app (the urgent call always).
            var callApp = service == BookingService.PhoneVideo ? app ?? CallApp.WhatsApp : service.IsUrgent ? CallApp.WhatsApp : null;
            var request = new BookRequest(Guid.NewGuid(), State.Person.Id, Intake.Id, service, at, turn.TurnId, b.Rules.BufferMinutes,
                Intake.MatterType, b.Hold.Until(plan.Now, at), callApp);
            var outcome = await desk.BookAsync(b, settings, request, plan.Now, ct);
            var a = outcome?.AppointmentId is { } id ? await OwnAsync(desk, id, ct) : null;
            if (service.IsUrf && a is { State: AppointmentInfo.PendingPayment or AppointmentInfo.Confirmed } && a.Service == service.Code
                && Urf is { State: UrfCase.DocumentsPending or UrfCase.Booked } u)
            {
                Urf = u with { State = UrfCase.Booked, AppointmentId = a.Id }; // B-11.6: the case has its time in the office
                UrfChanged = true;
            }

            switch (outcome?.Status)
            {
                case BookStatus.Held or BookStatus.Exists when a is { State: AppointmentInfo.PendingPayment }:
                    SayHold(a, b);
                    break;
                case BookStatus.BookedPaid or BookStatus.Exists when a is { State: AppointmentInfo.Confirmed }:
                    plan.Say(TextKeys.BookingPaid, Fill: Describe(a));
                    break;
                case BookStatus.HasHold when a is { HoldUntil: { } until }:
                    // P3: one hold at a time, so every receipt is for a booking we know.
                    plan.Say(TextKeys.BookingHoldOne, Fill: new Dictionary<string, string>(Describe(a))
                    {
                        ["deadline"] = BookingWords.Deadline(until, plan.Now),
                    });
                    break;
                case BookStatus.AlreadyBooked or BookStatus.Exists:
                    await ShowExistingAsync(desk, outcome.AppointmentId, ct);
                    break;
                default:
                    await OfferTimesAsync(desk, b, settings, service, plan.Now, TextKeys.BookingSlotTaken, null, ct, app: app);
                    break;
            }
        }

        /// <summary>B-08.4 (1.13): the hold with its steps, the amount, where to pay and the exact time the receipt is due.</summary>
        private void SayHold(AppointmentInfo a, BookingSettings b)
        {
            var fill = new Dictionary<string, string>(Describe(a))
            {
                ["amount"] = BookingWords.Money(a.Amount),
                ["deadline"] = BookingWords.Deadline(a.HoldUntil ?? a.Start, plan.Now),
            };
            if (b.Office.HasPayment)
            {
                fill["instapay"] = b.Office.InstaPay;
                fill["wallet"] = b.Office.Wallet;
            }
            else
            {
                // P1: the payment details are not written yet. The text keeps its open slots and is
                // not sent (never «InstaPay: » with nothing after it); the office gets a task.
                plan.Task(PendingTask.BookingMessageFailed);
            }

            plan.Say(TextKeys.BookingHold, Fill: fill);
        }

        /// <summary>
        /// v1.33 (B-09): the urgent call held at the first moment the lawyer is free (off the slot grid, no minimum notice), and
        /// where to pay; not today → first when the lawyer answers urgent calls (urgent_night). No calendar → as any booking.
        /// </summary>
        private async Task UrgentHoldAsync(BookingDesk desk, BookingSettings b, HazemSettings settings, CancellationToken ct)
        {
            // Asked again while his urgent hold waits: that hold is no obstacle (book_appointment replaces it).
            var mine = await desk.UpcomingForAsync(State.Person.Id, plan.Now, ct) is { State: AppointmentInfo.PendingPayment } h && ServiceOf(h).IsUrgent
                ? h.Id
                : (Guid?)null;
            BookOutcome? outcome = null;
            for (var attempt = 0; attempt < 2 && outcome is null or { Status: BookStatus.Taken }; attempt++) // taken a moment ago: once more
            {
                var free = await desk.FirstFreeAsync(b, settings, plan.Now, mine, ct);
                if (!free.CalendarAvailable)
                {
                    plan.Say(TextKeys.BookingUnavailable);
                    plan.Task(PendingTask.BookingUnavailable);
                    return;
                }

                if (free.Start is not { } start)
                {
                    break;
                }

                outcome = await desk.BookUrgentAsync(b, new BookRequest(Guid.NewGuid(), State.Person.Id, Intake.Id, BookingService.Urgent, start,
                    turn.TurnId, b.Rules.BufferMinutes, Intake.MatterType, UrgentRules.HoldUntil(b.Hold, plan.Now, start), CallApp.WhatsApp), ct);
            }

            var a = outcome?.AppointmentId is { } id ? await OwnAsync(desk, id, ct) : null;
            switch (outcome?.Status)
            {
                case BookStatus.Held or BookStatus.Exists when a is { State: AppointmentInfo.PendingPayment }:
                    SayUrgentPay(a, b, await LaterAsync(desk, a, ct));
                    break;
                case BookStatus.BookedPaid or BookStatus.Exists when a is { State: AppointmentInfo.Confirmed } && ServiceOf(a).IsUrgent:
                    SayUrgentPaid(a, b, await LaterAsync(desk, a, ct)); // a receipt he already sent pays for it (B-05)
                    break;
                case BookStatus.HasHold when a is { HoldUntil: { } until }:
                    plan.Say(TextKeys.BookingHoldOne, Fill: new Dictionary<string, string>(Describe(a))
                    {
                        ["deadline"] = BookingWords.Deadline(until, plan.Now),
                    });
                    break;
                case BookStatus.AlreadyBooked or BookStatus.Exists:
                    await ShowExistingAsync(desk, outcome.AppointmentId, ct);
                    break;
                default:
                    plan.Say(TextKeys.BookingNoSlots);
                    plan.Task(PendingTask.BookingUnavailable);
                    break;
            }
        }

        /// <summary>
        /// v1.33 (B-09): urgent_pay with the amount and where to pay (as the hold, P1: without the office's details it is not
        /// sent and the office gets a task); before it urgent_night when the lawyer is not working now (<paramref name="later"/>),
        /// so he knows before he pays.
        /// </summary>
        private void SayUrgentPay(AppointmentInfo a, BookingSettings b, bool later)
        {
            if (later && a.Start > plan.Now.AddMinutes(b.Urgent.CallWithinMinutes))
            {
                plan.Say(TextKeys.UrgentNight, Fill: new Dictionary<string, string> { ["opens"] = UrgentTexts.Opens(a.Start) });
            }

            var fill = new Dictionary<string, string> { ["amount"] = BookingWords.Money(a.Amount) };
            if (b.Office.HasPayment)
            {
                fill["instapay"] = b.Office.InstaPay;
                fill["wallet"] = b.Office.Wallet;
            }
            else
            {
                plan.Task(PendingTask.BookingMessageFailed);
            }

            plan.Say(TextKeys.UrgentPay, Fill: fill);
        }

        /// <summary>
        /// v1.33 (B-09): the receipt came and the call has its time: within urgent.call_within_minutes → urgent_now; later today
        /// (the lawyer is in a call) → urgent_after; the lawyer not working now (<paramref name="later"/>) → v1.42's urgent_later
        /// («هيكلم حضرتك [اليوم] الساعة [الساعة]»: no confirmation to wait for, the lawyer checks the transfer himself), B-08's
        /// booking_paid while that text is not approved.
        /// </summary>
        private void SayUrgentPaid(AppointmentInfo a, BookingSettings b, bool later)
        {
            // v1.38: the office's urgent task once he has paid, not when he pressed the row. v1.110: the call's one task
            // (urgent_call): the lawyer's WhatsApp alert is his, so it e-mails nobody until that alert fails or nobody takes it.
            plan.Task(PendingTask.UrgentCall);
            if (a.Start <= plan.Now.AddMinutes(b.Urgent.CallWithinMinutes))
            {
                plan.Say(TextKeys.UrgentNow);
            }
            else if (!later)
            {
                plan.Say(TextKeys.UrgentAfter, Fill: new Dictionary<string, string> { ["time"] = BookingWords.Time(a.Start) });
            }
            else
            {
                plan.Say(TextKeys.UrgentLater, TextKeys.BookingPaid, Describe(a));
            }
        }

        /// <summary>
        /// v1.40 (B-09): the call is not «later today, the lawyer is in a call»: it is another day, or the panel's hours are closed
        /// now (01:30 at night with the call at 10:00 is the same date, and the lawyer is asleep, not in a call).
        /// </summary>
        private async Task<bool> LaterAsync(BookingDesk desk, AppointmentInfo a, CancellationToken ct) =>
            BookingDesk.Today(a.Start) != BookingDesk.Today(plan.Now) || !await desk.OpenNowAsync(plan.Now, ct);

        /// <summary>The client's booking with «change» and «cancel»; none → the office, as before TASK 08.</summary>
        private async Task ShowExistingAsync(BookingDesk desk, Guid? id, CancellationToken ct)
        {
            var a = id is { } known ? await OwnAsync(desk, known, ct) : await desk.UpcomingForAsync(State.Person.Id, plan.Now, ct);
            if (a is not { IsOpen: true } || a.Start <= plan.Now)
            {
                HandToOffice(TextKeys.RescheduleOrCancel, PendingTask.RescheduleOrCancel);
                return;
            }

            plan.Ask(TextKeys.BookingExisting, new ReplyChoices(InteractivePayload.Buttons,
            [
                new ReplyChoice(BookingChoice.Change(a.Id), TextKeys.BtnReschedule),
                new ReplyChoice(BookingChoice.Cancel(a.Id), TextKeys.BtnCancelBooking),
            ]), Fill: Describe(a));
        }

        /// <summary>B-15 (P6): the one free change, 12 hours before or more; otherwise the lawyer decides.</summary>
        private async Task StartChangeAsync(BookingDesk desk, BookingSettings b, HazemSettings settings, Guid id, CancellationToken ct)
        {
            if (await OwnAsync(desk, id, ct) is not { IsOpen: true } a || a.Start <= plan.Now)
            {
                await ShowExistingAsync(desk, null, ct);
                return;
            }

            if (a.State == AppointmentInfo.PendingPayment)
            {
                // B-15 (1.13): a hold is not moved, it is replaced by the time he picks; not counted as the free change.
                await OfferTimesAsync(desk, b, settings, ServiceOf(a), plan.Now, TextKeys.BookingChooseSlot, null, ct, app: a.CallApp);
                return;
            }

            if (a.Reschedules >= 1 || a.Start - plan.Now < TimeSpan.FromHours(12))
            {
                plan.Say(TextKeys.RescheduleOrCancel);
                plan.Task(PendingTask.LateReschedule);
                return;
            }

            await OfferTimesAsync(desk, b, settings, ServiceOf(a), plan.Now, TextKeys.BookingChooseSlot, a.Id, ct);
        }

        private async Task ChangeToAsync(BookingDesk desk, BookingSettings b, HazemSettings settings, Guid id, DateTimeOffset at,
            CancellationToken ct)
        {
            if (await OwnAsync(desk, id, ct) is not { State: AppointmentInfo.Confirmed } a)
            {
                await ShowExistingAsync(desk, null, ct);
                return;
            }

            if (a.Reschedules >= 1 || a.Start - plan.Now < TimeSpan.FromHours(12))
            {
                plan.Say(TextKeys.RescheduleOrCancel);
                plan.Task(PendingTask.LateReschedule);
                return;
            }

            switch (await desk.MoveAsync(b, settings, a, at, turn.TurnId, plan.Now, ct))
            {
                case MoveStatus.Moved or MoveStatus.Exists:
                    plan.Say(TextKeys.BookingRescheduled, Fill: new Dictionary<string, string>
                    {
                        ["day"] = BookingWords.Day(at, plan.Now),
                        ["time"] = BookingWords.Time(at),
                    });
                    break;
                case MoveStatus.Taken:
                    await OfferTimesAsync(desk, b, settings, ServiceOf(a), plan.Now, TextKeys.BookingSlotTaken, a.Id, ct);
                    break;
                case MoveStatus.NotAllowed:
                    plan.Say(TextKeys.RescheduleOrCancel);
                    plan.Task(PendingTask.LateReschedule);
                    break;
                default:
                    await ShowExistingAsync(desk, null, ct);
                    break;
            }
        }

        /// <summary>
        /// The client cancels. A hold: nothing was paid. A confirmed booking, B-22: within 24 hours of his
        /// receipt (and before it starts) a full refund, which the office transfers; later none.
        /// </summary>
        private async Task CancelAsync(BookingDesk desk, Guid id, CancellationToken ct)
        {
            var a = await OwnAsync(desk, id, ct);
            if (a is { State: AppointmentInfo.CancelledByClient })
            {
                plan.Say(TextKeys.BookingCancelled); // pressed twice
                return;
            }

            if (a is not { IsOpen: true } || !await desk.CancelAsync(a.Id, AppointmentInfo.CancelledByClient, ct))
            {
                await ShowExistingAsync(desk, null, ct);
                return;
            }

            if (a.State == AppointmentInfo.PendingPayment)
            {
                plan.Say(TextKeys.BookingHoldCancelled);
                return;
            }

            if (await desk.PaymentAsync(a.Id, ct) is not { ProofAt: { } paidAt })
            {
                plan.Say(TextKeys.BookingCancelled); // booked before TASK 09 and never paid: the office checks
                plan.Task(PendingTask.BookingCancelled);
                return;
            }

            if (plan.Now - paidAt <= TimeSpan.FromHours(24) && plan.Now < a.Start)
            {
                if (await desk.RequestRefundAsync(a.Id, "client_within_24h", ct) is not null)
                {
                    plan.Say(TextKeys.RefundFull);
                    plan.Task(PendingTask.Refund);
                }
                else
                {
                    plan.Say(TextKeys.BookingCancelled); // marked «ما وصلش»: nothing to give back, the office checks
                    plan.Task(PendingTask.BookingCancelled);
                }

                return;
            }

            plan.Say(TextKeys.RefundNone);
            plan.Task(PendingTask.BookingCancelled);
        }

        /// <summary>
        /// TASK 12 (B-18): «هحضر ✅» from a reminder, for the appointment's current time only. A reminder of a time that
        /// moved tells the new one (nothing recorded); a booking that ended or was cancelled → his current one, or the office.
        /// </summary>
        private async Task AttendAsync(BookingDesk desk, Guid id, DateTimeOffset at, CancellationToken ct)
        {
            if (await OwnAsync(desk, id, ct) is not { State: AppointmentInfo.Confirmed } a || a.Start <= plan.Now)
            {
                if (booking is null)
                {
                    HandToOffice(TextKeys.RescheduleOrCancel, PendingTask.RescheduleOrCancel);
                }
                else
                {
                    await ShowExistingAsync(desk, null, ct);
                }

                return;
            }

            if (a.Start != at)
            {
                plan.Say(TextKeys.ReminderOldButton, Fill: Describe(a));
                return;
            }

            await desk.ConfirmAttendanceAsync(a.Id, a.Start, ct);
            plan.Say(TextKeys.ReminderAttendOk, Fill: Describe(a));
        }

        /// <summary>The appointment, only if it is this client's (an id in a button is never trusted alone).</summary>
        private async Task<AppointmentInfo?> OwnAsync(BookingDesk desk, Guid id, CancellationToken ct) =>
            await desk.FindAppointmentAsync(id, ct) is { } a && a.PersonId == State.Person.Id ? a : null;

        private static BookingService ServiceOf(AppointmentInfo a) => BookingService.ByCode(a.Service) ?? BookingService.PhoneVideo;

        private Dictionary<string, string> Describe(AppointmentInfo a) => new()
        {
            ["service"] = ServiceOf(a).Name,
            ["day"] = BookingWords.Day(a.Start, plan.Now),
            ["time"] = BookingWords.Time(a.Start),
        };

        private void InService(string key)
        {
            plan.Say(key, TextKeys.ConsultationOffer);
            plan.Task(PendingTask.ServiceRequest);
            Check(Intake.MoveTo(IntakeState.InServiceFlow));
        }

        /// <summary>
        /// TASK 10 (B-16.1), v1.43: a written service's text. Words about it («بتعملوا عقود؟»، «بكام؟») are a question, not an
        /// order: its text with «✅ ابدأ الطلب» under it, and nothing opens. The order (waiting for its documents) and the office's
        /// task open only when the client starts it: that button or the services list's row (the same id), or his papers
        /// (<see cref="RespondToPapers"/>). Without the written services: the text and the office's task, as before.
        /// </summary>
        private void AskService(string key, Service service, string row)
        {
            Check(Intake.MoveTo(IntakeState.InServiceFlow));
            if (!servicesOn || !MayOrder || ServiceKind.Requested(service) is not { } kind)
            {
                plan.Say(key, TextKeys.ConsultationOffer);
                plan.Task(PendingTask.ServiceRequest);
                return;
            }

            var open = situation.Facts.Order is { } o && o.Kind == kind.Code; // v1.111: its order is open already
            if (ServiceRow.In(turn) is { IsMenu: false, IsTell: false })
            {
                // he pressed it: started. v1.111 (Ahmed Amin's chat: «✅ ابدأ الطلب» got the text he had just read, word for word,
                // and nothing said the request had started): under its text, or with its order open, he is told it is open
                // and what to send; from the services list (its text not read yet), its text as before.
                if (open || situation.RepliedRecently(key))
                {
                    plan.Say(TextKeys.ServiceOrderOpened, key, new Dictionary<string, string> { ["service"] = kind.Name });
                }
                else
                {
                    plan.Say(key, TextKeys.ConsultationOffer);
                }

                plan.Task(PendingTask.ServiceRequest);
                ServiceToOpen = kind;
                return;
            }

            // v1.111 (the same chat: «ورق زي ايه مش معايا ورق انا» after it opened got its answer, then the service's text and
            // «✅ ابدأ الطلب» again): its order is open, so nothing is started again.
            // v1.112 (Ahmed Amin's chat, 2026-11-14 10:16: the car's details and «ممكن تضيف شرط جزائي؟», read as naming the
            // service again, got «طلب حضرتك مستني الورق», and the question never reached the office; the owner: «اعمل كدا»):
            // what he writes about his open request is his words to the office, never its status in their place (v1.43: the
            // status only when he asks for it). The writer answers it from the office facts, else tells him it reached the
            // office, which gets it (one task: his later messages join it).
            if (open)
            {
                if (!plan.Steps.Any(s => !IsGreeting(s.Key)))
                {
                    plan.Say(TextKeys.ServiceDetail, TextKeys.ServiceCheck);
                    plan.Task(PendingTask.ServiceQuestion);
                }

                return;
            }

            plan.Ask(key, new ReplyChoices(InteractivePayload.Buttons, [new ReplyChoice(ServiceRow.Id(row), TextKeys.BtnStartOrder)]),
                fallback: TextKeys.ConsultationOffer);
        }

        /// <summary>
        /// v1.43: papers (an image or a document) right after Hazem told a written service and asked for them, with nothing
        /// else waiting for a file: they start that order, as «راجعلي العقد ده» with the contract does (B-16.1 + B-16.2).
        /// </summary>
        public void RespondToPapers(ServiceKind kind)
        {
            ServiceToOpen = kind;
            FilesToOrder = true;
            plan.Say(TextKeys.ServiceFilesReceived);
            plan.Task(PendingTask.ServicePricing);
            Check(Intake.MoveTo(IntakeState.InServiceFlow));
        }

        /// <summary>
        /// B-16.1 + B-16.2 in one turn: «راجعلي العقد ده» with the contract. The order opens and takes the turn's
        /// documents (after the flow); the client hears they arrived, not «ابعتلي صورة العقد».
        /// </summary>
        private bool OrderWithFiles(Service? service)
        {
            if (!servicesOn || !MayOrder || ServiceKind.Requested(service) is not { } kind || !turn.Messages.Any(IsStoredFile))
            {
                return false;
            }

            ServiceToOpen = kind;
            FilesToOrder = true;
            plan.Say(TextKeys.ServiceFilesReceived);
            plan.Task(PendingTask.ServicePricing);
            Check(Intake.MoveTo(IntakeState.InServiceFlow));
            return true;
        }

        /// <summary>A task and a reply without any contact time (B-06: the promises wait for the panel).</summary>
        private void HandToOffice(string key, string task)
        {
            plan.Say(key);
            plan.Task(task);
            Check(Intake.MoveTo(IntakeState.HandedToStaff));
        }

        /// <summary>
        /// v1.115 (the owner, of a chat where a client sent a medical report and, asked to tell his matter, said it was his
        /// report, then got «معلش لو مش واضح»): asked to tell his matter, he told something whose need the AI cannot place (his
        /// story, a report, papers). Hazem says he got it and asks what he needs the office to do about it, with the services and
        /// a person («وصلني اللي بعته 👍 محتاج المكتب يساعد حضرتك في إيه بخصوصه؟»), never «احكيلي الموضوع» again. A second time
        /// it is the same step again, so v1.111 says it in new words or «معلش لو مش واضح…».
        /// </summary>
        private void TellOrAskNeed()
        {
            if (plan.AskNeedOn && (situation.RepliedLast(TextKeys.ServicesTell) || situation.RepliedLast(TextKeys.AskNeed)))
            {
                plan.Ask(TextKeys.AskNeed, new ReplyChoices(InteractivePayload.Buttons,
                [
                    new ReplyChoice(ServiceRow.Id(ServiceRow.Menu), TextKeys.BtnServicesList),
                    new ReplyChoice(ServiceRow.Id(ServiceRow.Human), TextKeys.BtnTalkToOffice),
                ]));
                return;
            }

            plan.Say(TextKeys.ServicesTell);
        }

        /// <summary>A turn with no words: it never reaches the AI (T-09); answered by its type.</summary>
        private void AnswerMediaOnly()
        {
            if (AnswerMediaProblems())
            {
                return;
            }

            if (turn.Messages.LastOrDefault(m => m.Type is MessageType.Image or MessageType.Document or MessageType.Video
                    && m.Media?.Status == MediaStatus.Stored) is { } media)
            {
                plan.Say(TextKeys.MediaReceived, Fill: new Dictionary<string, string> { ["media"] = MediaName(media.Type) });
            }
            else if (turn.Messages.Any(m => m.Type == MessageType.Location))
            {
                plan.Say(TextKeys.LocationReceived);
            }

            // Reactions and stickers: no answer.
        }

        /// <summary>One notice for the worst file problem in the turn, if any.</summary>
        private bool AnswerMediaProblems()
        {
            var m = turn.Messages;
            var key = m.Any(x => x.Media?.Status == MediaStatus.TooLarge) ? TextKeys.MediaTooLarge
                : m.Any(x => x.Media?.Status == MediaStatus.Rejected) ? TextKeys.MediaRejected
                : m.Any(x => x.Media?.Status == MediaStatus.Failed) ? TextKeys.MediaFailed
                : m.Any(x => x.Type == MessageType.Audio && x.Transcript?.Status != Transcript.Done) ? TextKeys.VoiceFailed
                : m.Any(x => x.Type == MessageType.Unsupported) ? TextKeys.Unsupported
                : null;
            if (key is null)
            {
                return false;
            }

            plan.Say(key);
            return true;
        }

        private static string MediaName(MessageType type) => type switch
        {
            MessageType.Image => "الصورة",
            MessageType.Video => "الفيديو",
            _ => "المستند",
        };

        private void RememberRequest()
        {
            if (c is not null && IsRequest(c.Intent))
            {
                Intake.Remember(new PendingRequest(Classification.Code(c.Intent),
                    c.Service is { } s ? Classification.Code(s) : null, Classification.Code(c.Mode)));
            }
        }

        /// <summary>Intents that ask for something Hazem must come back to after the name.</summary>
        private static bool IsRequest(Intent i) =>
            i is not (Intent.Greeting or Intent.ProvideName or Intent.ThanksOrClosing or Intent.Other or Intent.Abusive);

        private static Classification ToClassification(PendingRequest p) => new(
            StateName.Parse<Intent>(p.Intent),
            p.Service is null ? null : StateName.Parse<Service>(p.Service),
            p.ConsultationMode is null ? ConsultationMode.Unknown : StateName.Parse<ConsultationMode>(p.ConsultationMode),
            null, 1, null, null);

        /// <summary>Typed text only (not captions or transcripts): what a client types as a name.</summary>
        private string PlainText() =>
            string.Join(' ', turn.Messages.Where(m => m.Type == MessageType.Text).Select(m => m.Text));
    }

    // TASK 08: what the booking still has to do after the flow (it needs the calendar and the database).
    private abstract record BookingWork;

    private sealed record OfferTimes(BookingService Service, DateTimeOffset? After, string IntroKey, Guid? Moving,
        IReadOnlyDictionary<string, string>? Fill = null, string? App = null) : BookingWork;

    private sealed record PickTime(BookingService Service, DateTimeOffset At, string? App = null) : BookingWork;

    /// <summary>v1.33 (B-09): the urgent call held at the first free moment, then where to pay.</summary>
    private sealed record UrgentHold : BookingWork;

    /// <summary>1.25 (B-23): «تحب المكالمة تبقى على إيه؟» before the times of a phone or video consultation.</summary>
    private sealed record AskCallApp : BookingWork;

    private sealed record ShowExisting(Guid? Id) : BookingWork;

    /// <summary>v1.79: he wants another call (WhatsApp, FaceTime, a normal call, Meet) for his held or paid time.</summary>
    private sealed record CallAppChange(string App) : BookingWork;

    private sealed record StartChange(Guid Id) : BookingWork;

    private sealed record ChangeTo(Guid Id, DateTimeOffset At) : BookingWork;

    private sealed record MoreChanges(Guid Id, DateTimeOffset After) : BookingWork;

    private sealed record CancelIt(Guid Id) : BookingWork;

    private sealed record RefundIt(Guid Id) : BookingWork;

    private sealed record Receipted(ReceiptOutcome Outcome) : BookingWork;

    /// <summary>TASK 12: «هحضر ✅» under the reminder of the appointment's time <paramref name="At"/>.</summary>
    private sealed record AttendIt(Guid Id, DateTimeOffset At) : BookingWork;

    /// <summary>TASK 12: «تغيير أو إلغاء» under a reminder.</summary>
    private sealed record ReminderChange(Guid Id) : BookingWork;

    private sealed class Plan(DateTimeOffset now)
    {
        public DateTimeOffset Now => now;

        public List<ReplyStep> Steps { get; } = [];

        public List<PendingTask> Tasks { get; } = [];

        /// <summary>v1.49: the panel's hours now (open, or the next opening), for the offer's urgent line; null without the urgent call.</summary>
        public (bool Open, DateTimeOffset? Opens)? HoursNow { get; set; }

        /// <summary>v1.49: the texts the new choices need are approved (a fallback or a missing title drops every button).</summary>
        public bool PhoneCallOn { get; set; }

        /// <summary>v1.122: booking_call_again is active (the call question asked again in its own words).</summary>
        public bool CallAgainOn { get; set; }

        public bool UrgentButtonOn { get; set; }

        public bool UrgentNightOn { get; set; }

        /// <summary>v1.84: the answers to a question about the Urfi case («أيوه… ينفع»، «للأسف…») and their two buttons are approved.</summary>
        public bool CaseAnswersOn { get; set; }

        /// <summary>v1.86: «أيوه، لو دي أول جوازة للزوجة لازم يكون معاها حد من أهلها موافق…» is approved and active.</summary>
        public bool GuardianNeededOn { get; set; }

        /// <summary>v1.90: «أيوه، العقد عندنا لازم يكون فيه شاهدين…» is approved and active.</summary>
        public bool WitnessesNeededOn { get; set; }

        /// <summary>v1.90: «المستشار هيوضح النقطة دي لحضرتك في الميعاد.» is approved and active.</summary>
        public bool QuestionLaterOn { get; set; }

        /// <summary>v1.87: «طيب، مين تاني من أهل الزوجة موجود وموافق: {{options}}؟» is approved and active.</summary>
        public bool GuardianOtherOn { get; set; }

        /// <summary>v1.84: hazem.urf_case_said with understanding v2: the Urfi case as one list (off: exactly as v1.81).</summary>
        public bool CaseSaidOn { get; set; }

        /// <summary>v1.99: «ميعاد حضرتك ({{service}}) كان {{day}} الساعة {{time}}، وعدّى خلاص.» is approved and active.</summary>
        public bool PastTimeOn { get; set; }

        /// <summary>
        /// v1.111: the whole answer is what the client got last time (the forbidden rule 2), and the writer says it in new words
        /// that first answer what he just wrote; not written → «معلش لو مش واضح…» (v1.39).
        /// </summary>
        public bool Repeated { get; set; }

        public void Say(string key, string? fallback = null, IReadOnlyDictionary<string, string>? Fill = null) =>
            Steps.Add(new ReplyStep(key, fallback, Fill));

        /// <summary>A text with buttons or a list under it (TASK 08).</summary>
        public void Ask(string key, ReplyChoices choices, IReadOnlyDictionary<string, string>? Fill = null, string? fallback = null) =>
            Steps.Add(new ReplyStep(key, fallback, Fill, choices));

        /// <summary>v1.115: the office's hours of the day from the panel (booking.office_*): B-06's promises and due times follow them.</summary>
        public Office.Domain.Booking.MinuteRange? OfficeWindow { get; set; }

        /// <summary>v1.115: «وصلني اللي بعته 👍 محتاج المكتب يساعد حضرتك في إيه بخصوصه؟» and its two buttons are approved.</summary>
        public bool AskNeedOn { get; set; }

        /// <summary>v1.116: «📁 أنا موكل حالي» and the answer after it are approved: the button shows under the welcome.</summary>
        public bool ClientButtonOn { get; set; }

        /// <summary>A staff task, due by the B-06 table (v1.115: with the office's hours).</summary>
        public void Task(string kind, Guid? staffId = null)
        {
            if (Tasks.All(t => t.Kind != kind))
            {
                Tasks.Add(new PendingTask(kind, OfficeHours.DueAt(now, OfficeWindow), staffId));
            }
        }
    }
}
