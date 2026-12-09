using System.Text.Json.Nodes;
using Office.Application.Booking;
using Office.Application.Ports;
using Office.Application.Turns;
using Office.Application.UseCases;

namespace Office.Application.Chatwoot;

/// <summary>
/// DECISIONS v1.119 (TASK 22 Part A; the owner, 2026-12-09: «أنا إيه اللي بيفتح كلامي مع العميل؟ التمبلت… وعشان برضو الناس اللي
/// هناك يبقوا واصله لهم الفكرة، هنحط كاونتر كده بسيط»). WhatsApp lets a free reply out only within 24 hours of the client's last
/// message; after that only an approved template. Where each Chatwoot conversation stands, as a label the staff see in the list.
/// </summary>
public static class WindowLabel
{
    /// <summary>More than <see cref="Soon"/> left: reply as usual.</summary>
    public const string Open = "الرد-مفتوح";

    /// <summary><see cref="Soon"/> or less left.</summary>
    public const string Closing = "باقي-أقل-من-ساعتين";

    /// <summary>The 24 hours are over (or he never wrote): only «📩 ابعت رسالة متابعة».</summary>
    public const string Closed = "محتاج-رسالة-متابعة";

    public static readonly TimeSpan Soon = TimeSpan.FromHours(2);

    public static IReadOnlyList<string> All { get; } = [Open, Closing, Closed];

    /// <summary>The label for a window that ends at <paramref name="until"/> (null: no message from him ever).</summary>
    public static string For(DateTimeOffset? until, DateTimeOffset now) =>
        until is not { } u || u <= now ? Closed : u - now <= Soon ? Closing : Open;

    /// <summary>
    /// The conversation's attribute «الرد مفتوح لحد»: «الثلاثاء 9/12 3:35 م», empty when closed. v1.120: a date, never «النهارده» or
    /// «بكرة», which would be wrong the next day (the attribute stays until the window moves).
    /// </summary>
    public static string Until(DateTimeOffset? until, DateTimeOffset now) =>
        until is { } u && u > now ? When(u) : "";

    /// <summary>v1.120: the end as a moment (ISO 8601, UTC) for the countdown inside Chatwoot; empty when he never wrote.</summary>
    public static string UntilAt(DateTimeOffset? until) =>
        until is { } u ? u.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>«الثلاثاء 9/12 3:35 م» (Cairo).</summary>
    public static string When(DateTimeOffset at) => $"{BookingWords.Date(at)} {BookingWords.Time(at)}";
}

/// <summary>
/// v1.120 (the owner, 2026-12-09: «هُم بيركّزوا أكتر على الchat… عايزها تكون موجودة في الchat بشكل كبير»; the plan, «اعمل
/// الاتنين»): in a conversation the office holds, a private note where the staff type, each time its window changes. Never on
/// the first label a conversation gets (no flood on the first round), never while Hazem holds it.
/// </summary>
public static class WindowNote
{
    public static string? For(string? before, string now, DateTimeOffset? until) =>
        before is null || before == now ? null
        : now == WindowLabel.Closing && until is { } closes
            ? $"⏳ فاضل أقل من ساعتين والشات يتقفل (لحد {WindowLabel.When(closes)}). لو محتاج ترد على العميل، رد دلوقتي."
        : now == WindowLabel.Closed
            ? "🔒 الشات اتقفل: عدّت 24 ساعة من آخر رسالة للعميل. الرد العادي مش هيوصله. دوس «📩 ابعت رسالة متابعة» من الماكروز."
        : now == WindowLabel.Open && until is { } open
            ? $"🟢 العميل كتب، والشات مفتوح تاني لحد {WindowLabel.When(open)} (24 ساعة)."
        : null;
}

/// <summary>A Chatwoot conversation as the window worker sees it: what it shows now, and whether the office holds it.</summary>
public sealed record WindowThread(string WaId, long ConversationId, string? Label, DateTimeOffset? Until, bool OfficeHolds);

/// <summary>The template the staff send to reopen a client (2.1). Its words live at Meta; these are only for Chatwoot's copy.</summary>
public static class FollowUpTemplate
{
    public const string Named = "office_follow_up";
    public const string NoName = "office_follow_up_noname";

    /// <summary>The bodies as submitted (n8n/templates/whatsapp-templates.json), for the copy shown in Chatwoot.</summary>
    public const string NamedBody =
        "السلام عليكم {{1}}، معاك مكتب المستشار سعد فتحي سعد للمحاماة. حابين نكمّل مع حضرتك بخصوص {{2}}. برجاء الرد على الرسالة دي عشان نستكمل طلبك.";

    public const string NoNameBody =
        "السلام عليكم، معاك مكتب المستشار سعد فتحي سعد للمحاماة. حابين نكمّل مع حضرتك بخصوص {{1}}. برجاء الرد على الرسالة دي عشان نستكمل طلبك.";

    /// <summary>The words the staff put in a private note (the macro «📩 ابعت رسالة متابعة» writes them) to ask for it.</summary>
    public const string Trigger = "📩 ابعت رسالة متابعة";

    public static bool IsTrigger(string? note) => note?.Trim().StartsWith(Trigger, StringComparison.Ordinal) == true;

    public static (string Template, string[] Values, string Shown) Fill(string? name, string topic)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return (NoName, [topic], NoNameBody.Replace("{{1}}", topic, StringComparison.Ordinal));
        }

        var n = name.Trim();
        return (Named, [n, topic], NamedBody.Replace("{{1}}", n, StringComparison.Ordinal).Replace("{{2}}", topic, StringComparison.Ordinal));
    }
}

/// <summary>What the office has open for a client, for {{2}} (first match wins), and his name for {{1}}.</summary>
public sealed record FollowUpFacts(string? Name, string? ServiceOrder, bool UrfCase, bool Appointment, string? TaskTopic)
{
    public const string Fallback = "طلبك مع المكتب";

    public string Topic() =>
        ServiceOrder is { Length: > 0 } s ? $"طلب {s}"
        : UrfCase ? "طلب العرفي"
        : Appointment ? "ميعاد الاستشارة"
        : TaskTopic is { Length: > 0 } t ? t
        : Fallback;
}

public interface IFollowUpStore
{
    /// <summary>When each client's 24 hours end (app.wa_window_until); a client who never wrote is missing.</summary>
    Task<IReadOnlyDictionary<string, DateTimeOffset>> WindowsAsync(IReadOnlyCollection<string> waIds, CancellationToken ct);

    /// <summary>The last follow-up sent to him, if any.</summary>
    Task<DateTimeOffset?> LastSentAsync(string waId, CancellationToken ct);

    Task<FollowUpFacts> FactsAsync(string waId, CancellationToken ct);

    Task RecordAsync(string waId, long conversationId, long? byUser, string outcome, string? template, string? error, CancellationToken ct);

    /// <summary>«كلّم العميل تليفون»: the template could not go out.</summary>
    Task CallTaskAsync(string waId, string key, CancellationToken ct);

    /// <summary>Chatwoot's threads with the label and the end they show now, and whether the office holds the client (the worker).</summary>
    Task<IReadOnlyList<WindowThread>> ThreadsAsync(CancellationToken ct);

    /// <summary>What the conversation shows now: its label and the end of its window.</summary>
    Task SaveWindowAsync(string waId, string label, DateTimeOffset? until, CancellationToken ct);
}

/// <summary>«📩 ابعت رسالة متابعة» (2.2): the template, once per silence, never while a free reply can still go.</summary>
public sealed class FollowUps(IChatwootApi api, IChatwootStore threads, IFollowUpStore store, SendOutbound send, StaffEvents staff,
    TimeProvider clock)
{
    public const string Requester = "chatwoot:follow_up";

    public enum Result
    {
        Ignored,
        Sent,
        WindowOpen,
        AlreadySent,
        Failed,
    }

    public async Task<Result> SendAsync(long conversationId, long? byUser, CancellationToken ct)
    {
        if (await threads.FindThreadByConversationAsync(conversationId, ct) is not { } thread)
        {
            return Result.Ignored;
        }

        var now = clock.GetUtcNow();
        var until = (await store.WindowsAsync([thread.WaId], ct)).TryGetValue(thread.WaId, out var u) ? u : (DateTimeOffset?)null;
        if (until > now)
        {
            await store.RecordAsync(thread.WaId, conversationId, byUser, "window_open", null, null, ct);
            await NoteAsync(conversationId, FollowUpText.WindowOpen(until.Value, now), ct);
            return Result.WindowOpen;
        }

        // once per silence: a follow-up after his last message means he has not answered it yet
        if (await store.LastSentAsync(thread.WaId, ct) is { } last && (until is null || last > until.Value - TimeSpan.FromHours(24)))
        {
            await store.RecordAsync(thread.WaId, conversationId, byUser, "already_sent", null, null, ct);
            await NoteAsync(conversationId, FollowUpText.AlreadySent(last, now), ct);
            return Result.AlreadySent;
        }

        var facts = await store.FactsAsync(thread.WaId, ct);
        var (template, values, shown) = FollowUpTemplate.Fill(facts.Name, facts.Topic());
        var key = $"chatwoot:follow_up:{conversationId}:{now.ToUnixTimeSeconds() / 60}";
        var components = new JsonArray(new JsonObject
        {
            ["type"] = "body",
            ["parameters"] = new JsonArray(values.Select(v => (JsonNode?)new JsonObject { ["type"] = "text", ["text"] = v }).ToArray()),
        });

        SendResult result;
        try
        {
            result = await send.SendAsync(new OutboundMessage(ActionType.SendTemplate, thread.WaId, key, Requester,
                TemplateName: template, Language: "ar", Components: components), ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            result = new SendResult(key, false, ErrorCode: "send_failed");
        }

        if (!result.Ok)
        {
            await store.RecordAsync(thread.WaId, conversationId, byUser, "failed", template, Short(result.ErrorCode), ct);
            await store.CallTaskAsync(thread.WaId, key, ct);
            await NoteAsync(conversationId, FollowUpText.Failed(result.ErrorCode), ct);
            return Result.Failed;
        }

        await store.RecordAsync(thread.WaId, conversationId, byUser, "sent", template, null, ct);
        // a staff action: the conversation stays with the office, Hazem does not answer his reply (B-12 counts from now)
        await staff.ApplyAsync(thread.WaId, StaffEvents.StaffReplied, now, ct);
        try
        {
            await api.PostAsync(conversationId, $"[رسالة متابعة]\n{shown}", ChatwootPost.Outgoing, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or ChatwootException)
        {
            // the client has it; the copy is a courtesy
        }

        await NoteAsync(conversationId, FollowUpText.Sent, ct);
        return Result.Sent;
    }

    /// <summary>
    /// The worker (2.3): each conversation's label and the end of its window, changed in Chatwoot only when they changed. v1.120:
    /// a new end with the same label (he wrote again while it was open) updates the time only, so «الرد مفتوح لحد» and the
    /// countdown are never behind; a new label in a conversation the office holds also leaves a note. How many changed.
    /// </summary>
    public async Task<int> RefreshLabelsAsync(CancellationToken ct)
    {
        if (!api.Configured)
        {
            return 0;
        }

        var open = await store.ThreadsAsync(ct);
        if (open.Count == 0)
        {
            return 0;
        }

        var now = clock.GetUtcNow();
        var windows = await store.WindowsAsync([.. open.Select(t => t.WaId)], ct);
        var changed = 0;
        foreach (var t in open)
        {
            var until = windows.TryGetValue(t.WaId, out var u) ? u : (DateTimeOffset?)null;
            var label = WindowLabel.For(until, now);
            var newLabel = label != t.Label;
            if (!newLabel && SameMinute(until, t.Until))
            {
                continue;
            }

            try
            {
                await api.SetWindowAsync(t.ConversationId, newLabel ? label : null, WindowLabel.Until(until, now), WindowLabel.UntilAt(until), ct);
                await store.SaveWindowAsync(t.WaId, label, until, ct);
                changed++;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or ChatwootException)
            {
                continue; // the next round tries again
            }

            if (newLabel && t.OfficeHolds && WindowNote.For(t.Label, label, until) is { } note)
            {
                await NoteAsync(t.ConversationId, note, ct);
            }
        }

        return changed;
    }

    private async Task NoteAsync(long conversationId, string text, CancellationToken ct)
    {
        try
        {
            await api.PostAsync(conversationId, text, ChatwootPost.PrivateNote, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or ChatwootException)
        {
            // a note is a courtesy
        }
    }

    private static string? Short(string? code) => code is null ? null : code.Length <= 80 ? code : code[..80];

    private static bool SameMinute(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b is null : b is not null && Math.Abs((a.Value - b.Value).TotalSeconds) < 60;
}

/// <summary>The staff's notes (2.2), in plain Arabic.</summary>
public static class FollowUpText
{
    public const string Sent = "📩 اتبعتت رسالة المتابعة. أول ما العميل يرد، الشات هيتفتح وتقدر ترد عليه عادي.";

    /// <summary>Added under a staff reply refused for WhatsApp's 24 hours.</summary>
    public const string Hint = "لو عايز تكلّمه، دوس «📩 ابعت رسالة متابعة» من الماكروز.";

    public static string WindowOpen(DateTimeOffset until, DateTimeOffset now) =>
        $"الشات لسه مفتوح لحد {BookingWords.Row(until, now)}، اكتب للعميل عادي. رسالة المتابعة بفلوس ومش محتاجها دلوقتي.";

    public static string AlreadySent(DateTimeOffset last, DateTimeOffset now) =>
        $"اتبعتله رسالة متابعة {BookingWords.Row(last, now)} ولسه ما ردش. استنى رده أو كلّمه تليفون.";

    public static string Failed(string? code) => code switch
    {
        "OUTSIDE_24H_WINDOW" or null or "send_failed" => "رسالة المتابعة ما اتبعتتش. اتعملت مهمة «كلّم العميل تليفون».",
        _ => $"رسالة المتابعة ما اتبعتتش ({code}). غالبًا Meta لسه ما وافقتش على القالب، أو مفيش وسيلة دفع على حساب واتساب. اتعملت مهمة «كلّم العميل تليفون».",
    };
}
