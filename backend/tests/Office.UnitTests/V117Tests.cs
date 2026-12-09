using Office.Application.Chatwoot;
using Office.Application.Conversations;
using Office.Application.Panel;
using Office.Application.Ports;
using Office.Application.Texts;
using Office.Application.Turns;
using Office.Application.UseCases;
using Office.Domain.Booking;
using Office.Domain.Clients;
using Office.Domain.Common;
using Office.Domain.Tasks;

namespace Office.UnitTests;

/// <summary>
/// DECISIONS v1.117 (the owner, 2026-11-15, «تمام نفّذ»). (1) B-06's line in the office's last hour says it may still answer today.
/// (2) «معاك [الاسم] من مكتب…» before a staff member's reply that brings the office in, and (3) «معاك حازم تاني…» when the
/// conversation goes back to Hazem. (5–7) Chatwoot's lines: a picture links to «المستندات», a voice note that could not be
/// written out says so, a sticker goes as it is.
/// </summary>
public sealed class V117LastHourTests
{
    private static readonly MinuteRange TenToEight = new(600, 1200);

    [Theory]
    [InlineData(19, 10, true)] // the owner's 19:10
    [InlineData(19, 0, true)]
    [InlineData(18, 59, false)]
    [InlineData(20, 0, false)] // closed: the line of v1.115
    [InlineData(21, 52, false)]
    [InlineData(9, 30, false)]
    public void The_last_hour_is_the_hour_before_the_closing(int hour, int minute, bool last) =>
        Assert.Equal(last, OfficeHours.InLastHour(AvailabilityTests.At(19, hour, minute), TenToEight));

    [Fact]
    public void Without_office_hours_it_is_the_hour_before_midnight()
    {
        MinuteRange? none = null;
        Assert.True(OfficeHours.InLastHour(AvailabilityTests.At(19, 23, 30), none));
        Assert.False(OfficeHours.InLastHour(AvailabilityTests.At(19, 22, 59), none));
    }
}

/// <summary>v1.119 (TASK 22 Part A): the 24-hour label, the template's words and {{2}}.</summary>
public sealed class V119FollowUpRulesTests
{
    private static readonly DateTimeOffset Now = AvailabilityTests.At(19, 12);

    [Fact]
    public void The_label_follows_the_time_left()
    {
        Assert.Equal(WindowLabel.Open, WindowLabel.For(Now.AddHours(24), Now));
        Assert.Equal(WindowLabel.Open, WindowLabel.For(Now.AddHours(2).AddMinutes(1), Now));
        Assert.Equal(WindowLabel.Closing, WindowLabel.For(Now.AddHours(2), Now));
        Assert.Equal(WindowLabel.Closing, WindowLabel.For(Now.AddMinutes(1), Now));
        Assert.Equal(WindowLabel.Closed, WindowLabel.For(Now, Now));
        Assert.Equal(WindowLabel.Closed, WindowLabel.For(Now.AddMinutes(-1), Now));
        Assert.Equal(WindowLabel.Closed, WindowLabel.For(null, Now)); // he never wrote
    }

    [Fact]
    public void What_is_open_for_him_in_order()
    {
        Assert.Equal("طلب مراجعة العقد", new FollowUpFacts(null, "مراجعة العقد", true, true, "x").Topic());
        Assert.Equal("طلب العرفي", new FollowUpFacts(null, null, true, true, "x").Topic());
        Assert.Equal("ميعاد الاستشارة", new FollowUpFacts(null, null, false, true, "x").Topic());
        Assert.Equal("x", new FollowUpFacts(null, null, false, false, "x").Topic());
        Assert.Equal(FollowUpFacts.Fallback, new FollowUpFacts(null, null, false, false, null).Topic());
    }

    [Fact]
    public void The_words_shown_are_the_template_s_filled()
    {
        Assert.Equal(
            "السلام عليكم أحمد، معاك مكتب المستشار سعد فتحي سعد للمحاماة. حابين نكمّل مع حضرتك بخصوص طلب العرفي. برجاء الرد على الرسالة دي عشان نستكمل طلبك.",
            FollowUpTemplate.Fill("أحمد", "طلب العرفي").Shown);
        Assert.StartsWith("السلام عليكم، معاك", FollowUpTemplate.Fill(" ", "x").Shown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("📩 ابعت رسالة متابعة", true)]
    [InlineData("  📩 ابعت رسالة متابعة لو سمحت", true)]
    [InlineData("⚠️ الرد ده ما اتبعتش… دوس «📩 ابعت رسالة متابعة»", false)] // Hazem's own hint never triggers it
    [InlineData(null, false)]
    public void Only_the_macro_s_note_asks_for_it(string? note, bool trigger) => Assert.Equal(trigger, FollowUpTemplate.IsTrigger(note));
}

public sealed class V117ChatwootTextTests
{
    private const string Link = "https://panel.example.test/documents?client=00000000-0000-0000-0000-0000000000aa";

    [Theory]
    [InlineData("Mohamed Emad", "maintenance", "Mohamed")]
    [InlineData("الأستاذ سعد فتحي سعد", Permissions.Lawyer, "أستاذ سعد")]
    [InlineData("المستشار سعد فتحي", Permissions.Lawyer, "أستاذ سعد")]
    [InlineData("ياسمين أحمد", Permissions.Staff, "ياسمين")]
    [InlineData("   ", Permissions.Staff, null)]
    public void The_client_hears_the_first_name_and_a_lawyer_s_title(string display, string role, string? said) =>
        Assert.Equal(said, ChatwootText.FirstName(display, role));

    [Fact]
    public void A_picture_or_a_paper_links_to_the_client_s_files_and_stays_there()
    {
        var picture = new IncomingMessage("w1", MessageType.Image, null, null, null, "صورة البطاقة",
            new MediaRef(MediaStatus.Stored, "office-sensitive", "k1", "image/jpeg"));
        var paper = new IncomingMessage("w2", MessageType.Document, null, null, null, null,
            new MediaRef(MediaStatus.Stored, "office-sensitive", "k2", "application/pdf"));

        Assert.Equal($"[📷 صورة — افتحها من «المستندات»]\n{Link}\nصورة البطاقة", ChatwootText.Client(picture, Link));
        Assert.Equal($"[📄 ملف — افتحه من «المستندات»]\n{Link}", ChatwootText.Client(paper, Link));
        Assert.Equal("[📄 ملف — بتتفتح من لوحة المكتب]", ChatwootText.Client(paper)); // no panel on the internet: as before
    }

    [Fact]
    public void A_voice_note_shows_its_words_or_says_they_could_not_be_written_out()
    {
        var media = new MediaRef(MediaStatus.Stored, "office-media", "k3", "audio/ogg", Voice: true);
        var heard = new IncomingMessage("w3", MessageType.Audio, null, null, null, null, media, new Transcript(Transcript.Done, "الجلسة بكرة", "ar"));
        var failed = new IncomingMessage("w4", MessageType.Audio, null, null, null, null, media, new Transcript(Transcript.Failed, null, "ar"));

        Assert.Equal("[🎤 رسالة صوتية]\n«الجلسة بكرة»", ChatwootText.Client(heard, Link));
        Assert.Equal("[🎤 رسالة صوتية — ما اتفرّغتش]", ChatwootText.Client(failed, Link));
    }

    [Fact]
    public void The_panel_s_link_is_made_only_when_the_panel_is_on_the_internet()
    {
        var id = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
        Assert.Equal(Link, new PanelLinks("https://panel.example.test/").Documents(id));
        Assert.Null(new PanelLinks("http://127.0.0.1:8080").Documents(id));
        Assert.Null(new PanelLinks(null).Documents(id));
    }

    [Fact]
    public void A_sticker_goes_with_its_file_from_the_media_bucket_only()
    {
        PendingTurn Turn(string bucket) => new("wt:1", "201000000171", null,
            [new IncomingMessage("w5", MessageType.Sticker, null, null, null, null, new MediaRef(MediaStatus.Stored, bucket, "s1", "image/webp"))],
            [], 0, 0);

        var item = Assert.Single(ChatwootMirror.Posts(Turn("office-media")));
        Assert.Equal(("[🙂 ستيكر]", "office-media", "s1"), (item.Content, item.File?.Bucket, item.File?.Key));
        Assert.Null(Assert.Single(ChatwootMirror.Posts(Turn("office-sensitive"))).File); // never the sensitive bucket
    }
}

/// <summary>v1.117 from WhatsApp (the flow of <see cref="BookingFlowTests"/>; its texts of v1.115).</summary>
public sealed partial class BookingFlowTests
{
    private const string LastHourText = "المكتب بيرد لحد {{closes}}، ولو محدش لحق يرد النهارده، حد من المكتب هيرد على حضرتك هنا بكرة من الساعة {{opens}} 🙏";

    [Fact]
    public async Task V117_in_the_office_s_last_hour_he_hears_it_may_still_answer_today()
    {
        OfficeAnswersOn();
        _texts[TextKeys.OfficeAnswersLastHour] = new ApprovedText(TextKeys.OfficeAnswersLastHour, 1, LastHourText, 300, true);
        _now = AvailabilityTests.At(19, 19, 10); // the owner's 19:10

        var d = await Say("عايز اكلم حد من المكتب");
        Assert.Equal([TextKeys.HumanRequest, TextKeys.OfficeAnswersLastHour], Keys(d));
        Assert.Equal("المكتب بيرد لحد 8 بالليل، ولو محدش لحق يرد النهارده، حد من المكتب هيرد على حضرتك هنا بكرة من الساعة 10 الصبح 🙏",
            d.Actions[^1].Text);
        Assert.Equal(AvailabilityTests.At(20, 10), Assert.Single(d.Effects!.Tasks).DueAt); // B-06 as in v1.115
    }

    [Fact]
    public async Task V117_after_the_closing_and_with_its_text_off_the_line_of_v1_115()
    {
        OfficeAnswersOn();
        _texts[TextKeys.OfficeAnswersLastHour] = new ApprovedText(TextKeys.OfficeAnswersLastHour, 1, LastHourText, 300, true);
        _now = AvailabilityTests.At(19, 21, 52);
        Assert.Equal([TextKeys.HumanRequest, TextKeys.OfficeAnswersLater], Keys(await Say("عايز اكلم حد من المكتب")));

        _texts[TextKeys.OfficeAnswersLastHour] = _texts[TextKeys.OfficeAnswersLastHour] with { Active = false };
        _now = AvailabilityTests.At(20, 19, 10);
        Assert.Equal(TextKeys.OfficeAnswersLater, Keys(await Say("عايز اكلم حد من المكتب"))[^1]);
    }

    [Fact]
    public async Task V117_back_with_hazem_twelve_hours_after_the_staff_he_hears_it_before_the_answer()
    {
        OfficeAnswersOn();
        _texts[TextKeys.HazemBack] = new ApprovedText(TextKeys.HazemBack, 1, "معاك حازم تاني من مكتب المستشار سعد فتحي سعد للمحاماة 🙏 لو محتاج أي حاجة، اكتبلي هنا.", 300, true);
        _now = AvailabilityTests.At(19, 12);
        await Say("عايز اكلم حد من المكتب");
        Assert.True(_rows[Number].Conversation.StaffReplied(_now.AddHours(1)).IsOk); // the office answered him at 13:00

        _now = AvailabilityTests.At(19, 15); // two hours on: the office still has him, Hazem says nothing new
        Assert.DoesNotContain(TextKeys.HazemBack, Keys(await Say("عايز اكلم حد من المكتب")));

        _now = AvailabilityTests.At(20, 12); // 23 hours after the staff's last message: back with Hazem
        var back = await Say("عايز اكلم حد من المكتب");
        Assert.Equal([TextKeys.HazemBack, TextKeys.HumanRequest], Keys(back));
        Assert.Equal(ConversationState.BotActive, _rows[Number].Conversation.State);
    }
}

/// <summary>Chatwoot's side of v1.117: who is with the client, and a sticker as it is.</summary>
public sealed class V117ChatwootEventsTests
{
    private const string WaId = "201000000171";
    private const long Staff = 7;
    private static readonly DateTimeOffset Now = AvailabilityTests.At(19, 12);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Gateway gateway = new();
    private readonly Api api = new();
    private readonly Store store = new();
    private readonly Conversations conversations = new();
    private readonly Dictionary<string, ApprovedText> texts = new(StringComparer.Ordinal)
    {
        [TextKeys.StaffJoined] = new(TextKeys.StaffJoined, 1, "معاك {{name}} من مكتب المستشار سعد فتحي سعد للمحاماة 👋", 300, true),
        [TextKeys.HazemBack] = new(TextKeys.HazemBack, 1, "معاك حازم تاني من مكتب المستشار سعد فتحي سعد للمحاماة 🙏 لو محتاج أي حاجة، اكتبلي هنا.", 300, true),
    };

    private ChatwootEvents Events(DateTimeOffset at) =>
        new(api, store, new SendOutbound(gateway, new NoResults()), new StaffEvents(conversations), new Clock(at), new Texts(texts));

    private static ChatwootEvents.StaffMessage Reply(long id, string text = "أهلًا، أنا معاك") => new(id, 300, Staff, text, false);

    [Fact]
    public async Task The_office_joining_is_told_once_before_the_staff_member_s_reply()
    {
        Assert.Equal(ChatwootEvents.Result.Sent, await Events(Now).StaffWroteAsync(Reply(1), Ct));
        Assert.Equal(["معاك محمد من مكتب المستشار سعد فتحي سعد للمحاماة 👋", "أهلًا، أنا معاك"], gateway.Texts);
        Assert.Equal((ChatwootEvents.HazemSender, "chatwoot:1:joined"), (gateway.Sent[0].RequestedBy, gateway.Sent[0].IdempotencyKey));
        Assert.Equal([("معاك محمد من مكتب المستشار سعد فتحي سعد للمحاماة 👋", ChatwootPost.Outgoing)], api.Posts); // shown in Chatwoot as Hazem's

        await Events(Now.AddMinutes(10)).StaffWroteAsync(Reply(2, "تمام"), Ct); // the talk goes on: no second «معاك…»
        Assert.Equal(["معاك محمد من مكتب المستشار سعد فتحي سعد للمحاماة 👋", "أهلًا، أنا معاك", "تمام"], gateway.Texts);
    }

    [Fact]
    public async Task Twelve_hours_on_the_office_joins_again()
    {
        await Events(Now).StaffWroteAsync(Reply(1), Ct);
        await Events(Now.AddHours(13)).StaffWroteAsync(Reply(2, "صباح الخير"), Ct);

        Assert.Equal(2, gateway.Texts.Count(t => t?.StartsWith("معاك محمد", StringComparison.Ordinal) == true));
    }

    [Fact]
    public async Task Without_a_panel_account_or_with_the_text_off_the_reply_goes_alone()
    {
        store.Account = null; // Chatwoot's own administrator
        await Events(Now).StaffWroteAsync(Reply(1), Ct);
        Assert.Equal(["أهلًا، أنا معاك"], gateway.Texts);

        conversations.Fresh();
        store.Account = ("محمد عماد", Permissions.Staff);
        texts.Remove(TextKeys.StaffJoined);
        await Events(Now).StaffWroteAsync(Reply(2), Ct);
        Assert.Equal(["أهلًا، أنا معاك", "أهلًا، أنا معاك"], gateway.Texts);
    }

    [Fact]
    public async Task Back_with_hazem_the_client_hears_it_and_a_refusal_shows_as_a_note()
    {
        await Events(Now).StaffWroteAsync(Reply(1), Ct);
        Assert.Equal(ChatwootEvents.Result.HandedBack, await Events(Now.AddMinutes(30)).ResolvedAsync(300, Ct));
        Assert.Equal("معاك حازم تاني من مكتب المستشار سعد فتحي سعد للمحاماة 🙏 لو محتاج أي حاجة، اكتبلي هنا.", gateway.Texts[^1]);
        Assert.Equal(ConversationState.BotActive, conversations.State!.Conversation.State);

        await Events(Now.AddMinutes(40)).StaffWroteAsync(Reply(2), Ct); // the office again after Hazem had him: told again
        gateway.Refuse = "OUTSIDE_24H_WINDOW";
        await Events(Now.AddDays(2)).ResolvedAsync(300, Ct);
        Assert.Contains(api.Posts, p => p.Kind == ChatwootPost.PrivateNote && p.Content.Contains("OUTSIDE_24H_WINDOW", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_sticker_shows_as_it_is_and_as_its_kind_when_its_file_cannot_be_read()
    {
        var sticker = new IncomingMessage("w9", MessageType.Sticker, null, null, null, null, new MediaRef(MediaStatus.Stored, "office-media", "s9", "image/webp"));
        store.Turns.Add(new PendingTurn("wt:9", WaId, null, [sticker], [], 0, 0));
        await new ChatwootMirror(api, store, new Clock(Now), new Files(found: true)).SyncAsync(Ct);
        Assert.Equal([("sticker.webp", "image/webp")], api.Files);

        store.Turns.Add(new PendingTurn("wt:10", WaId, null, [sticker with { Wamid = "w10" }], [], 0, 0));
        await new ChatwootMirror(api, store, new Clock(Now), new Files(found: false)).SyncAsync(Ct);
        Assert.Equal(("[🙂 ستيكر]", ChatwootPost.Incoming), api.Posts[^1]);
    }

    // ---------- v1.119 (TASK 22 Part B): the client's voice note plays in Chatwoot, whoever holds the chat ----------

    [Fact]
    public async Task V119_a_voice_note_goes_with_its_file_and_its_words_under_it()
    {
        var media = new MediaRef(MediaStatus.Stored, "office-media", "v1", "audio/ogg; codecs=opus", Voice: true);
        var heard = new IncomingMessage("w11", MessageType.Audio, null, null, null, null, media, new Transcript(Transcript.Done, "الجلسة بكرة", "ar"));
        store.Turns.Add(new PendingTurn("wt:11", WaId, null, [heard], [], 0, 0));
        await new ChatwootMirror(api, store, new Clock(Now), new Files(found: true)).SyncAsync(Ct);
        Assert.Equal([("voice.ogg", "audio/ogg; codecs=opus")], api.Files);
        Assert.Equal(["[🎤 رسالة صوتية]\n«الجلسة بكرة»"], api.FileWords);
    }

    [Fact]
    public async Task V119_a_voice_note_not_written_out_still_plays_and_says_so()
    {
        var media = new MediaRef(MediaStatus.Stored, "office-media", "v2", "audio/ogg", Voice: true);
        var failed = new IncomingMessage("w12", MessageType.Audio, null, null, null, null, media, new Transcript(Transcript.Failed, null, "ar"));
        store.Turns.Add(new PendingTurn("wt:12", WaId, null, [failed], [], 0, 0));
        await new ChatwootMirror(api, store, new Clock(Now), new Files(found: true)).SyncAsync(Ct);
        Assert.Equal(["[🎤 رسالة صوتية — ما اتفرّغتش]"], api.FileWords);
    }

    [Fact]
    public async Task V119_a_voice_note_whose_file_cannot_be_read_shows_its_words_alone()
    {
        var media = new MediaRef(MediaStatus.Stored, "office-media", "v3", "audio/ogg", Voice: true);
        var heard = new IncomingMessage("w13", MessageType.Audio, null, null, null, null, media, new Transcript(Transcript.Done, "تمام", "ar"));
        store.Turns.Add(new PendingTurn("wt:13", WaId, null, [heard], [], 0, 0));
        await new ChatwootMirror(api, store, new Clock(Now), new Files(found: false)).SyncAsync(Ct);
        Assert.Empty(api.Files);
        Assert.Equal(("[🎤 رسالة صوتية]\n«تمام»", ChatwootPost.Incoming), api.Posts[^1]);
    }

    [Theory]
    [InlineData(MessageType.Audio, "audio/mpeg", false, "audio.mp3")]
    [InlineData(MessageType.Audio, "audio/mp4", true, "voice.m4a")]
    [InlineData(MessageType.Audio, null, true, "voice.ogg")]
    public void V119_the_audio_file_is_named_by_its_kind(MessageType type, string? mime, bool voice, string name)
    {
        var m = new IncomingMessage("w", type, null, null, null, null, new MediaRef(MediaStatus.Stored, "office-media", "k", mime, Voice: voice));
        Assert.Equal(name, ChatwootMirror.Playable(m)?.Filename);
    }

    [Fact]
    public void V119_pictures_papers_and_the_sensitive_bucket_never_go_as_files()
    {
        IncomingMessage Of(MessageType t, string bucket) => new("w", t, null, null, null, null, new MediaRef(MediaStatus.Stored, bucket, "k", "x/y"));
        Assert.Null(ChatwootMirror.Playable(Of(MessageType.Image, "office-sensitive")));
        Assert.Null(ChatwootMirror.Playable(Of(MessageType.Document, "office-sensitive")));
        Assert.Null(ChatwootMirror.Playable(Of(MessageType.Audio, "office-sensitive")));
        Assert.Null(ChatwootMirror.Playable(Of(MessageType.Video, "office-media")));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    private sealed class Texts(Dictionary<string, ApprovedText> texts) : IApprovedTexts
    {
        public Task<IReadOnlyDictionary<string, ApprovedText>> GetActiveAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, ApprovedText>>(texts.Where(kv => kv.Value.Active).ToDictionary());
    }

    private sealed class Gateway : IWhatsAppGateway
    {
        public List<OutboundMessage> Sent { get; } = [];

        public List<string?> Texts => [.. Sent.Select(m => m.Text)];

        public string? Refuse { get; set; }

        public Task<SendResult> SendAsync(OutboundMessage message, CancellationToken ct)
        {
            Sent.Add(message);
            return Task.FromResult(Refuse is null ? new SendResult(message.IdempotencyKey, true) : new SendResult(message.IdempotencyKey, false, ErrorCode: Refuse));
        }
    }

    private sealed class NoResults : ISendResultStore
    {
        public Task<int> UpsertAsync(string? turnId, IReadOnlyList<SendResult> results, string reportedBy, CancellationToken ct) => Task.FromResult(0);
    }

    /// <summary>One client's conversation, kept between the events as the database keeps it.</summary>
    private sealed class Conversations : IConversationStore
    {
        public Conversations() => Fresh();

        public ClientState? State { get; private set; }

        public void Fresh()
        {
            var person = Person.New(Office.Domain.Common.WaId.From(WaId));
            State = new ClientState(person, Conversation.Start(person), Intake.Open(person));
        }

        public Task<ClientState?> LoadAsync(string waId, CancellationToken ct) => Task.FromResult(State);

        public Task SaveConversationAsync(Conversation conversation, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class Api : IChatwootApi
    {
        public List<(string Content, ChatwootPost Kind)> Posts { get; } = [];

        public List<(string Name, string Type)> Files { get; } = [];

        public List<string> FileWords { get; } = [];

        public bool Configured => true;

        public Task<(long ContactId, string SourceId)> FindOrCreateContactAsync(string waId, string? name, CancellationToken ct) => Task.FromResult((1L, "s"));

        public Task<long> CreateConversationAsync(long contactId, string sourceId, CancellationToken ct) => Task.FromResult(300L);

        public Task<(int Contacts, int Conversations)> DeleteContactAsync(string waId, CancellationToken ct) => throw new NotSupportedException();

        public Task PostAsync(long conversationId, string content, ChatwootPost kind, CancellationToken ct)
        {
            Posts.Add((content, kind));
            return Task.CompletedTask;
        }

        public Task PostFileAsync(long conversationId, string content, ChatwootPost kind, string fileName, string contentType, Stream file,
            CancellationToken ct)
        {
            Files.Add((fileName, contentType));
            FileWords.Add(content);
            return Task.CompletedTask;
        }

        public Task<long> SystemUserIdAsync(CancellationToken ct) => Task.FromResult(1L);

        public Task<long> CreateUserAsync(string name, string email, CancellationToken ct) => throw new NotSupportedException();

        public Task SetRoleAsync(long userId, string? role, CancellationToken ct) => throw new NotSupportedException();

        public Task JoinInboxAsync(long userId, CancellationToken ct) => throw new NotSupportedException();

        public Task<string?> LoginUrlAsync(long userId, CancellationToken ct) => throw new NotSupportedException();

        public string ConversationUrl(long conversationId) => $"https://chat.test/{conversationId}";

        public List<(long Conversation, string? Label, string Until, string UntilAt)> Windows { get; } = [];

        public Task SetWindowAsync(long conversationId, string? label, string until, string untilAt, CancellationToken ct)
        {
            Windows.Add((conversationId, label, until, untilAt));
            return Task.CompletedTask;
        }
    }

    // ---------- v1.119 (TASK 22 Part A): «📩 ابعت رسالة متابعة» and the 24-hour labels ----------

    private sealed class FollowUpData : IFollowUpStore
    {
        public Dictionary<string, DateTimeOffset> Windows { get; } = new(StringComparer.Ordinal);

        public DateTimeOffset? LastSent { get; set; }

        public FollowUpFacts Facts { get; set; } = new("أحمد", null, false, true, null);

        public List<string> Outcomes { get; } = [];

        public List<string> CallTasks { get; } = [];

        public Dictionary<string, string?> Labels { get; } = new(StringComparer.Ordinal) { [WaId] = null };

        public Dictionary<string, DateTimeOffset?> Shown { get; } = new(StringComparer.Ordinal) { [WaId] = null };

        public bool OfficeHolds { get; set; }

        public Task<IReadOnlyDictionary<string, DateTimeOffset>> WindowsAsync(IReadOnlyCollection<string> waIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(Windows.Where(w => waIds.Contains(w.Key)).ToDictionary());

        public Task<DateTimeOffset?> LastSentAsync(string waId, CancellationToken ct) => Task.FromResult(LastSent);

        public Task<FollowUpFacts> FactsAsync(string waId, CancellationToken ct) => Task.FromResult(Facts);

        public Task RecordAsync(string waId, long conversationId, long? byUser, string outcome, string? template, string? error, CancellationToken ct)
        {
            Outcomes.Add(outcome);
            if (outcome == "sent")
            {
                LastSent = Now;
            }

            return Task.CompletedTask;
        }

        public Task CallTaskAsync(string waId, string key, CancellationToken ct)
        {
            CallTasks.Add(key);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<WindowThread>> ThreadsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WindowThread>>(Labels.Select(l => new WindowThread(l.Key, 300L, l.Value, Shown[l.Key], OfficeHolds)).ToList());

        public Task SaveWindowAsync(string waId, string label, DateTimeOffset? until, CancellationToken ct)
        {
            Labels[waId] = label;
            Shown[waId] = until;
            return Task.CompletedTask;
        }
    }

    private readonly FollowUpData followUpData = new();

    private FollowUps FollowUpsAt(DateTimeOffset now) =>
        new(api, store, followUpData, new SendOutbound(gateway, new NoResults()), new StaffEvents(conversations), new Clock(now));

    [Fact]
    public async Task V119_while_he_can_still_be_answered_no_template_goes()
    {
        followUpData.Windows[WaId] = Now.AddHours(3);
        Assert.Equal(FollowUps.Result.WindowOpen, await FollowUpsAt(Now).SendAsync(300, Staff, Ct));
        Assert.Empty(gateway.Sent);
        Assert.Contains(api.Posts, p => p.Kind == ChatwootPost.PrivateNote && p.Content.StartsWith("الشات لسه مفتوح", StringComparison.Ordinal));
    }

    [Fact]
    public async Task V119_after_the_24_hours_the_template_goes_with_his_name_and_what_is_open()
    {
        followUpData.Windows[WaId] = Now.AddHours(-5);
        Assert.Equal(FollowUps.Result.Sent, await FollowUpsAt(Now).SendAsync(300, Staff, Ct));
        var sent = Assert.Single(gateway.Sent);
        Assert.Equal((ActionType.SendTemplate, FollowUpTemplate.Named, "ar"), (sent.Type, sent.TemplateName, sent.Language));
        var values = sent.Components![0]!["parameters"]!.AsArray().Select(p => (string?)p!["text"]).ToArray();
        Assert.Equal(["أحمد", "ميعاد الاستشارة"], values);
        Assert.Contains(api.Posts, p => p.Kind == ChatwootPost.Outgoing && p.Content.Contains("السلام عليكم أحمد", StringComparison.Ordinal));
        Assert.Equal(ConversationState.HumanHandoff, conversations.State!.Conversation.State); // with the office, not Hazem
    }

    [Fact]
    public async Task V119_once_per_silence_then_again_after_he_answers()
    {
        followUpData.Windows[WaId] = Now.AddHours(-5);
        await FollowUpsAt(Now).SendAsync(300, Staff, Ct);
        Assert.Equal(FollowUps.Result.AlreadySent, await FollowUpsAt(Now.AddDays(2)).SendAsync(300, Staff, Ct));
        Assert.Single(gateway.Sent);

        // he answered the next day (the window moves past the follow-up), then went quiet again
        followUpData.Windows[WaId] = Now.AddDays(1).AddHours(24);
        Assert.Equal(FollowUps.Result.Sent, await FollowUpsAt(Now.AddDays(3)).SendAsync(300, Staff, Ct));
        Assert.Equal(2, gateway.Sent.Count);
    }

    [Fact]
    public async Task V119_a_refused_template_leaves_a_note_and_a_call_task()
    {
        followUpData.Windows[WaId] = Now.AddHours(-5);
        gateway.Refuse = "TEMPLATE_NOT_APPROVED";
        Assert.Equal(FollowUps.Result.Failed, await FollowUpsAt(Now).SendAsync(300, Staff, Ct));
        Assert.Single(followUpData.CallTasks);
        Assert.Contains(api.Posts, p => p.Kind == ChatwootPost.PrivateNote && p.Content.Contains("TEMPLATE_NOT_APPROVED", StringComparison.Ordinal));
        Assert.Null(followUpData.LastSent); // not sent: the next try is allowed
    }

    [Fact]
    public async Task V119_without_a_name_the_noname_template_carries_the_topic_alone()
    {
        followUpData.Windows[WaId] = Now.AddHours(-30);
        followUpData.Facts = new(null, "مراجعة العقد", false, false, null);
        await FollowUpsAt(Now).SendAsync(300, Staff, Ct);
        var sent = Assert.Single(gateway.Sent);
        Assert.Equal(FollowUpTemplate.NoName, sent.TemplateName);
        Assert.Equal("طلب مراجعة العقد", (string?)sent.Components![0]!["parameters"]![0]!["text"]);
    }

    [Fact]
    public async Task V119_the_labels_change_in_chatwoot_only_when_they_change()
    {
        followUpData.Windows[WaId] = Now.AddHours(5);
        Assert.Equal(1, await FollowUpsAt(Now).RefreshLabelsAsync(Ct));
        Assert.Equal(0, await FollowUpsAt(Now.AddMinutes(1)).RefreshLabelsAsync(Ct)); // still open: no call
        Assert.Equal(1, await FollowUpsAt(Now.AddHours(4)).RefreshLabelsAsync(Ct));   // 1 h left
        Assert.Equal(1, await FollowUpsAt(Now.AddHours(6)).RefreshLabelsAsync(Ct));   // closed
        Assert.Equal([WindowLabel.Open, WindowLabel.Closing, WindowLabel.Closed], api.Windows.Select(w => w.Label));
        Assert.Equal("", api.Windows[^1].Until);
    }

    // ---------- v1.120: the window in Chatwoot (notes where the staff type, the time always current, the countdown's moment) ----------

    private List<string> Notes => [.. api.Posts.Where(p => p.Kind == ChatwootPost.PrivateNote).Select(p => p.Content)];

    [Fact]
    public async Task V120_an_office_held_chat_gets_a_note_at_each_change_never_on_its_first_label()
    {
        followUpData.OfficeHolds = true;
        followUpData.Windows[WaId] = Now.AddHours(5);
        await FollowUpsAt(Now).RefreshLabelsAsync(Ct);                 // first label: no note (no flood after a deploy)
        Assert.Empty(Notes);

        await FollowUpsAt(Now.AddHours(4)).RefreshLabelsAsync(Ct);     // 1 h left
        Assert.StartsWith("⏳ فاضل أقل من ساعتين", Assert.Single(Notes), StringComparison.Ordinal);

        await FollowUpsAt(Now.AddHours(6)).RefreshLabelsAsync(Ct);     // closed
        Assert.StartsWith("🔒 الشات اتقفل", Notes[^1], StringComparison.Ordinal);
        Assert.False(FollowUpTemplate.IsTrigger(Notes[^1]));             // the note never sends the template itself

        followUpData.Windows[WaId] = Now.AddHours(30);                   // he wrote again
        await FollowUpsAt(Now.AddHours(6).AddMinutes(1)).RefreshLabelsAsync(Ct);
        Assert.StartsWith("🟢 العميل كتب، والشات مفتوح تاني لحد", Notes[^1], StringComparison.Ordinal);
        Assert.Equal(3, Notes.Count);
    }

    [Fact]
    public async Task V120_a_chat_hazem_holds_gets_the_labels_but_no_notes()
    {
        followUpData.Windows[WaId] = Now.AddHours(5);
        await FollowUpsAt(Now).RefreshLabelsAsync(Ct);
        await FollowUpsAt(Now.AddHours(4)).RefreshLabelsAsync(Ct);
        await FollowUpsAt(Now.AddHours(6)).RefreshLabelsAsync(Ct);
        Assert.Equal(3, api.Windows.Count);
        Assert.Empty(Notes);
    }

    [Fact]
    public async Task V120_he_writes_again_while_open_the_time_moves_and_the_label_is_left_alone()
    {
        followUpData.Windows[WaId] = Now.AddHours(5);
        await FollowUpsAt(Now).RefreshLabelsAsync(Ct);
        followUpData.Windows[WaId] = Now.AddHours(24);                   // a new message: the end moves, still green
        Assert.Equal(1, await FollowUpsAt(Now.AddMinutes(1)).RefreshLabelsAsync(Ct));
        var update = api.Windows[^1];
        Assert.Null(update.Label);                                       // the labels are not touched
        Assert.Equal(WindowLabel.When(Now.AddHours(24)), update.Until);
        Assert.Equal(WindowLabel.UntilAt(Now.AddHours(24)), update.UntilAt);
        Assert.Equal(0, await FollowUpsAt(Now.AddMinutes(2)).RefreshLabelsAsync(Ct)); // nothing new: no call
    }

    [Fact]
    public void V120_the_end_is_a_date_never_today_or_tomorrow_and_a_moment_for_the_countdown()
    {
        var end = AvailabilityTests.At(20, 15, 35); // AvailabilityTests' day, 15:35 Cairo
        Assert.DoesNotContain("النهارده", WindowLabel.Until(end, end.AddHours(-1)), StringComparison.Ordinal);
        Assert.DoesNotContain("بكرة", WindowLabel.Until(end, end.AddHours(-20)), StringComparison.Ordinal);
        Assert.EndsWith("3:35 م", WindowLabel.Until(end, end.AddHours(-1)), StringComparison.Ordinal);
        Assert.Equal(end.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture), WindowLabel.UntilAt(end));
        Assert.Equal("", WindowLabel.UntilAt(null));
        Assert.Equal("", WindowLabel.Until(end, end.AddMinutes(1)));     // closed: «الرد مفتوح لحد» is empty
    }

    [Theory]
    [InlineData(null, WindowLabel.Closing)]
    [InlineData(WindowLabel.Open, WindowLabel.Open)]
    [InlineData(WindowLabel.Closed, WindowLabel.Closed)]
    public void V120_no_note_without_a_change(string? before, string now) => Assert.Null(WindowNote.For(before, now, Now.AddHours(1)));

    [Fact]
    public void V119_a_refused_reply_tells_the_staff_about_the_macro() =>
        Assert.Contains("📩 ابعت رسالة متابعة", ChatwootText.NotSent("OUTSIDE_24H_WINDOW"), StringComparison.Ordinal);

    private sealed class Store : IChatwootStore
    {
        private readonly HashSet<string> done = new(StringComparer.Ordinal);

        public (string DisplayName, string Role)? Account { get; set; } = ("محمد عماد", Permissions.Staff);

        public List<PendingTurn> Turns { get; } = [];

        public Task<ChatwootThread?> FindThreadAsync(string waId, CancellationToken ct) => Task.FromResult<ChatwootThread?>(new(WaId, 1, "s", 300));

        public Task<ChatwootThread?> FindThreadByConversationAsync(long conversationId, CancellationToken ct) =>
            Task.FromResult<ChatwootThread?>(new(WaId, 1, "s", 300));

        public Task SaveThreadAsync(ChatwootThread thread, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<PendingTurn>> PendingTurnsAsync(int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PendingTurn>>(Turns.Where(t => !done.Contains(t.TurnId)).ToList());

        public Task MarkTurnAsync(string turnId, bool ok, int attempts, int posted, DateTimeOffset? nextAt, string? error, CancellationToken ct)
        {
            if (ok)
            {
                done.Add(turnId);
            }

            return Task.CompletedTask;
        }

        public Task<bool> ClaimReplyAsync(long messageId, long conversationId, string waId, long? userId, CancellationToken ct) => Task.FromResult(true);

        public Task FinishReplyAsync(long messageId, string state, string? error, CancellationToken ct) => Task.CompletedTask;

        public Task<(string DisplayName, string Role)?> StaffAsync(long chatwootUserId, CancellationToken ct) =>
            Task.FromResult(chatwootUserId == Staff ? Account : null);
    }

    private sealed class Files(bool found) : IClientFiles
    {
        public bool Configured => true;

        public Task<ClientFile?> OpenAsync(ClientFileRef file, CancellationToken ct) =>
            Task.FromResult(found ? new ClientFile(new MemoryStream([1, 2, 3]), file.MimeType ?? "image/webp", 3, null) : null);
    }
}
