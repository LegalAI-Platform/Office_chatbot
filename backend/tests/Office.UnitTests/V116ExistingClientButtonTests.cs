using Office.Application.Conversations;
using Office.Application.Responders;
using Office.Application.Texts;
using Office.Domain.Clients;

namespace Office.UnitTests;

/// <summary>
/// DECISIONS v1.116 (the owner, 2026-11-14: «كنت عايز اضيف زرار موكل حالي… بحيث ان لما يدوس عليه يتبعت على طول مهمة ان في حد
/// عايز يكلم موظف في المكتب»; its place, «1»: the welcome's third button, the services list being full; the plan, «تمام نفّذ»).
/// «📁 أنا موكل حالي» is read by code, never by the AI: a current client's task at once (his staff member's when his number is on
/// the list, B-14), and with Chatwoot on the office answers him from then on, as «أكلم حد من المكتب» (B-12).
/// </summary>
public sealed partial class BookingFlowTests
{
    private static readonly Guid ClientsStaff = Guid.Parse("00000000-0000-0000-0000-0000000000bb");

    private const string FollowText =
        "تمام، بلّغت المكتب إن حضرتك عايز تتابع موضوعك، وحد من المكتب هيرد على حضرتك هنا. ولو تحب، اكتبلي اسم حضرتك وموضوع القضية عشان اللي هيرد يبقى عارف 🙏";

    private void ClientButtonOn()
    {
        _texts[TextKeys.BtnExistingClient] = new ApprovedText(TextKeys.BtnExistingClient, 1, "📁 أنا موكل حالي", 20, true);
        _texts[TextKeys.ExistingClientFollow] = new ApprovedText(TextKeys.ExistingClientFollow, 1, FollowText, 300, true);
        _texts[TextKeys.ExistingMatter] = new ApprovedText(TextKeys.ExistingMatter, 1, "رسالة حضرتك وصلت للمكتب، وهتتبلّغ للمسؤول عن موضوعك.", 300, true);
        _texts[TextKeys.ExistingOrNew] = new ApprovedText(TextKeys.ExistingOrNew, 1, "حضرتك بتتابع موضوع قائم مع المكتب، ولا عايز استشارة في موضوع جديد؟", 300, true);
        _script["السلام عليكم"] = new("greeting", null, "unknown", null, 0.9);
    }

    [Fact]
    public async Task V116_the_welcome_has_the_current_client_s_button_third()
    {
        ClientButtonOn();

        var welcome = Assert.Single((await Say("السلام عليكم")).Actions);
        Assert.Equal(HazemFlowTests.Approved[TextKeys.Welcome], welcome.Text); // the welcome's words as they were
        Assert.Equal(["sv:menu", "sv:tell", "sv:client"], welcome.Interactive!.Choices.Select(c => c.Id));
        Assert.Equal("📁 أنا موكل حالي", welcome.Interactive.Choices[2].Title);
    }

    [Theory]
    [InlineData(TextKeys.BtnExistingClient)]
    [InlineData(TextKeys.ExistingClientFollow)]
    public async Task V116_either_text_off_and_the_welcome_keeps_its_two_buttons(string off)
    {
        ClientButtonOn();
        _texts[off] = _texts[off] with { Active = false };

        var welcome = Assert.Single((await Say("السلام عليكم")).Actions);
        Assert.Equal(["sv:menu", "sv:tell"], welcome.Interactive!.Choices.Select(c => c.Id));
    }

    [Fact]
    public async Task V116_pressed_the_office_has_it_at_once_and_answers_him_from_then_on()
    {
        ClientButtonOn();
        _settings[HazemResponder.HandoffEnabledKey] = "true";
        await Say("السلام عليكم");

        var d = await Press("sv:client");
        Assert.Null(d.Effects!.Classification); // read by code, never by the AI
        Assert.Equal([TextKeys.ExistingClientFollow], Keys(d));
        Assert.Equal(FollowText, Assert.Single(d.Actions).Text);
        var task = Assert.Single(d.Effects.Tasks);
        Assert.Equal((PendingTask.ExistingClientMessage, (Guid?)null), (task.Kind, task.StaffId)); // not on the list: the office's
        Assert.Equal(ConversationState.HumanHandoff, _rows[Number].Conversation.State); // B-12: Hazem is silent from now on
    }

    [Fact]
    public async Task V116_without_chatwoot_the_task_is_made_and_hazem_carries_on()
    {
        ClientButtonOn();
        await Say("السلام عليكم");

        var d = await Press("sv:client");
        Assert.Equal(PendingTask.ExistingClientMessage, Assert.Single(d.Effects!.Tasks).Kind);
        Assert.Equal(ConversationState.BotActive, _rows[Number].Conversation.State);
    }

    [Fact]
    public async Task V116_a_listed_client_is_asked_with_the_button_and_his_own_staff_member_gets_it()
    {
        ClientButtonOn();
        _lists = new ClientOnList(ClientsStaff);

        var first = await Say("السلام عليكم");
        Assert.Contains(TextKeys.ExistingOrNew, Keys(first)); // B-04: he never sees the welcome
        var asked = Assert.Single(first.Actions, a => a.Interactive is not null);
        Assert.Equal("حضرتك بتتابع موضوع قائم مع المكتب، ولا عايز استشارة في موضوع جديد؟", asked.Text);
        Assert.Equal(["sv:client", "sv:menu"], asked.Interactive!.Choices.Select(c => c.Id));

        var d = await Press("sv:client");
        Assert.Equal([TextKeys.ExistingClientFollow], Keys(d)); // never a word that he is a client (B-04)
        var task = Assert.Single(d.Effects!.Tasks);
        Assert.Equal((PendingTask.ExistingClientMessage, (Guid?)ClientsStaff), (task.Kind, task.StaffId));
    }

    [Fact]
    public async Task V116_after_the_office_s_hours_he_hears_when_it_answers_and_the_task_is_due_at_its_opening()
    {
        OfficeAnswersOn();
        ClientButtonOn();
        _now = AvailabilityTests.At(19, 21, 52);
        await Say("السلام عليكم");

        var d = await Press("sv:client");
        Assert.Equal([TextKeys.ExistingClientFollow, TextKeys.OfficeAnswersLater], Keys(d));
        Assert.Equal(AvailabilityTests.At(20, 10), Assert.Single(d.Effects!.Tasks).DueAt);
    }

    [Fact]
    public async Task V116_its_answer_switched_off_since_the_button_went_and_the_neutral_text_goes()
    {
        ClientButtonOn();
        await Say("السلام عليكم");
        _texts[TextKeys.ExistingClientFollow] = _texts[TextKeys.ExistingClientFollow] with { Active = false };

        var d = await Press("sv:client");
        Assert.Equal("رسالة حضرتك وصلت للمكتب، وهتتبلّغ للمسؤول عن موضوعك.", Assert.Single(d.Actions).Text);
        Assert.Equal(PendingTask.ExistingClientMessage, Assert.Single(d.Effects!.Tasks).Kind);
    }

    private sealed class ClientOnList(Guid staff) : IClientLists
    {
        public Task<ListMatch> FindAsync(string waId, CancellationToken ct) =>
            Task.FromResult(new ListMatch(false, false, new ExistingClientEntry("محمد أحمد علي حسن", staff)));
    }
}
