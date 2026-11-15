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
            return Task.CompletedTask;
        }

        public Task<long> SystemUserIdAsync(CancellationToken ct) => Task.FromResult(1L);

        public Task<long> CreateUserAsync(string name, string email, CancellationToken ct) => throw new NotSupportedException();

        public Task SetRoleAsync(long userId, string? role, CancellationToken ct) => throw new NotSupportedException();

        public Task JoinInboxAsync(long userId, CancellationToken ct) => throw new NotSupportedException();

        public Task<string?> LoginUrlAsync(long userId, CancellationToken ct) => throw new NotSupportedException();

        public string ConversationUrl(long conversationId) => $"https://chat.test/{conversationId}";
    }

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
            Task.FromResult(found ? new ClientFile(new MemoryStream([1, 2, 3]), "image/webp", 3, null) : null);
    }
}
