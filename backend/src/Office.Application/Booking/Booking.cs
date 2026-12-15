using Office.Application.Prices;
using Office.Application.Responders;
using Office.Application.Turns;
using Office.Application.Understanding;
using Office.Domain.Booking;
using Office.Domain.Tasks;

namespace Office.Application.Booking;

// TASK 08 (DECISIONS v1.12): booking from WhatsApp. The hours and the rules come from the panel
// (hazem.booking_* and the booking.* settings), the busy times from the lawyer's Google Calendar,
// and two confirmed appointments can never overlap (hazem.book_appointment, one lock).

/// <summary>B-23: the services booked from the calendar, their length and price (the lawyer's list).</summary>
public sealed record BookingService(string Code, string Short, int Minutes, int Amount, string Name)
{
    public static BookingService PhoneVideo { get; } = new("consultation_phone_video", "pv", 15, 500, "استشارة بالتليفون أو الفيديو");
    public static BookingService Office { get; } = new("consultation_office", "of", 30, 1000, "مقابلة في المكتب");
    public static BookingService Urgent { get; } = new("consultation_urgent", "ur", 15, 1000, "استشارة عاجلة بالتليفون");

    // B-11 (1.15): the Urfi contract or divorce, in the office; the price comes from the witnesses (B-23), the length from
    // booking.urf_minutes (BookingSettings.Fit).
    public static BookingService UrfMarriageOffice { get; } = new("urf_marriage_office", "mo", 60, 5000, "عقد جواز عرفي (الشهود من المكتب)");
    public static BookingService UrfMarriageOwn { get; } = new("urf_marriage_own", "mw", 60, 4000, "عقد جواز عرفي (الشهود من طرفكم)");
    public static BookingService UrfDivorceOffice { get; } = new("urf_divorce_office", "do", 60, 5000, "طلاق عرفي (الشهود من المكتب)");
    public static BookingService UrfDivorceOwn { get; } = new("urf_divorce_own", "dw", 60, 4000, "طلاق عرفي (الشهود من طرفكم)");

    public static IReadOnlyList<BookingService> All { get; } = [PhoneVideo, Office, Urgent, UrfMarriageOffice, UrfMarriageOwn, UrfDivorceOffice, UrfDivorceOwn];

    public bool IsUrgent => Code == Urgent.Code;

    public bool IsUrf => Code.StartsWith("urf_", StringComparison.Ordinal);

    /// <summary>v1.113: held in the office (the meeting and the Urfi signing), so only inside the office's hours (booking.office_*).</summary>
    public bool AtOffice => Code == Office.Code || IsUrf;

    public static BookingService Urf(bool marriage, bool officeWitnesses) => (marriage, officeWitnesses) switch
    {
        (true, true) => UrfMarriageOffice,
        (true, false) => UrfMarriageOwn,
        (false, true) => UrfDivorceOffice,
        _ => UrfDivorceOwn,
    };

    public static BookingService? ByCode(string? code) => All.FirstOrDefault(s => s.Code == code || s.Short == code);
}

/// <summary>
/// B-23 (1.25): where the lawyer calls for a phone or video consultation (hazem.appointments.call_app). The client picks it
/// after «📞 تليفون أو فيديو»; an urgent call, and a booking from before 1.25, is WhatsApp.
/// </summary>
public static class CallApp
{
    public const string WhatsApp = "whatsapp";
    public const string FaceTime = "facetime";
    public const string Meet = "meet";
    public const string Phone = "phone"; // v1.49: a normal phone call from the office's number

    /// <summary>The code in a button id («bk:v:ft»).</summary>
    public static string Short(string app) => app switch { FaceTime => "ft", Meet => "gm", Phone => "ph", _ => "wa" };

    public static string? ByShort(string? s) => s switch { "wa" => WhatsApp, "ft" => FaceTime, "gm" => Meet, "ph" => Phone, _ => null };

    /// <summary>The words after «هيكلم حضرتك على» (like a service's name); null for Meet without its link (the text waits).</summary>
    public static string? Words(string? app, OfficeInfo office) => app switch
    {
        FaceTime => "FaceTime على نفس الرقم ده",
        Phone => "مكالمة تليفون عادية من رقم المكتب على نفس الرقم ده",
        Meet => office.MeetLink.Trim().Length > 0 ? $"لينك Google Meet ده: {office.MeetLink.Trim()}" : null,
        _ => "واتساب على نفس الرقم ده",
    };

    /// <summary>The panel's and the calendar's name.</summary>
    public static string Name(string? app) => app switch { FaceTime => "FaceTime", Meet => "Google Meet", Phone => "مكالمة عادية", _ => "واتساب" };

    // v1.122: the words that name each app (normalized as Courtesy.Normalize: ة→ه، أ→ا), Arabic and Franco
    private static readonly (string App, string[] Words)[] Said =
    [
        (WhatsApp, ["واتس", "وتس", "واتساب", "whatsapp", "whats", "wats"]),
        (FaceTime, ["فيس تايم", "فيستايم", "فيس تيم", "facetime", "face time", "ايفون", "iphone"]),
        (Phone, ["تليفون", "تلفون", "مكالمه عاديه", "مكالمه تليفون", "phone", "موبايل عادي", "خط عادي"]),
        (Meet, ["جوجل ميت", "ميتنج", "ميتينج", "google meet", "meet", "جوجل مييت"]),
    ];

    /// <summary>
    /// v1.122 (Moaz's chat on the server, 2026-12-16: «علي تلفون عادي او جوجل ميتنج» under the call buttons was not taken, and he
    /// was asked the same question four times without ever seeing the times): the apps his words name, each once.
    /// </summary>
    public static IReadOnlyList<string> Named(string? words)
    {
        if (string.IsNullOrWhiteSpace(words))
        {
            return [];
        }

        var said = " " + Office.Application.Understanding.Courtesy.Normalize(words) + " ";
        return [.. Said.Where(a => a.Words.Any(w => said.Contains(w, StringComparison.Ordinal))).Select(a => a.App)];
    }
}

/// <summary>The booking.* and office.* settings, read in every turn (the panel's changes count at once).</summary>
public sealed record BookingSettings(bool Enabled, BookingRules Rules, string CalendarId, OfficeInfo Office, HoldRules Hold, int UrfMinutes = 60,
    PriceList? PriceList = null)
{
    public const string HoldMinutesKey = "booking.hold_minutes";
    public const string HoldShortMinutesKey = "booking.hold_short_minutes";
    public const string HoldShortWithinKey = "booking.hold_short_within_hours";
    public const string HoldGapKey = "booking.hold_gap_minutes";
    public const string UrfMinutesKey = "booking.urf_minutes";

    /// <summary>1.25 (B-08): a transfer still not reviewed this many minutes before its appointment is an urgent task.</summary>
    public const string ReviewAlertKey = "booking.review_alert_minutes";

    public const int DefaultReviewAlertMinutes = 60;

    /// <summary>v1.50 (TASK 19): hours after an appointment ends before nobody's mark becomes «خلص (تلقائي)»; 0 = off.</summary>
    public const string AutoCompleteHoursKey = "booking.auto_complete_hours";

    public const int DefaultAutoCompleteHours = 3;

    /// <summary>B-11 (1.15): the Urfi appointment in the office, 15 minutes to 8 hours.</summary>
    public static bool UrfMinutesValid(int minutes) => minutes is >= 15 and <= 480;

    /// <summary>
    /// v1.113 (the owner, 2026-11-14: «المقابلات في المكتب من 10 الصبح ل 8 بالليل»): the minutes of the day (0–1440) the office's
    /// meetings and Urfi signings are kept inside, within the panel's hours. Both unset: the panel's hours for them too.
    /// </summary>
    public const string OfficeStartKey = "booking.office_start_minute";

    public const string OfficeEndKey = "booking.office_end_minute";

    public static bool OfficeWindowValid(int start, int end) => new MinuteRange(start, end).IsValid;

    /// <summary>v1.113: the office's hours of the day from the settings; null when unset (or not a range of the day).</summary>
    public static MinuteRange? OfficeWindowFrom(HazemSettings s) =>
        int.TryParse(s.Get(OfficeStartKey), out var start) && int.TryParse(s.Get(OfficeEndKey), out var end) && OfficeWindowValid(start, end)
            ? new MinuteRange(start, end)
            : null;

    public const string EnabledKey = "booking.enabled";
    public const string BufferKey = "booking.buffer_minutes";
    public const string MinNoticeKey = "booking.min_notice_hours";
    public const string HorizonKey = "booking.horizon_days";
    public const string MaxPerDayKey = "booking.max_per_day";
    public const string StepKey = "booking.slot_step_minutes";
    public const string OfferCountKey = "booking.offer_count";
    public const string CalendarIdKey = "booking.calendar_id";
    public const string GoogleBaseUrlKey = "booking.google_base_url";
    public const string ConflictAutoMessageKey = "booking.conflict_auto_message";

    public static IReadOnlyList<string> RuleKeys { get; } = [BufferKey, MinNoticeKey, HorizonKey, MaxPerDayKey, StepKey, OfferCountKey];

    public static BookingSettings From(HazemSettings s)
    {
        var d = BookingRules.Default;
        int Int(string key, int fallback) => int.TryParse(s.Get(key), out var v) ? v : fallback;
        var rules = new BookingRules(
            Int(BufferKey, d.BufferMinutes),
            Int(MinNoticeKey, d.MinNoticeHours),
            Int(HorizonKey, d.HorizonDays),
            int.TryParse(s.Get(MaxPerDayKey), out var max) && max > 0 ? max : null,
            Int(StepKey, d.SlotStepMinutes),
            Int(OfferCountKey, d.OfferCount));
        var h = HoldRules.Default;
        var hold = new HoldRules(Int(HoldMinutesKey, h.Minutes), Int(HoldShortMinutesKey, h.ShortMinutes), Int(HoldShortWithinKey, h.ShortWithinHours),
            Int(HoldGapKey, h.GapMinutes));
        return new(s.Flag(EnabledKey), rules.Problem() is null ? rules : d, s.Get(CalendarIdKey), OfficeInfo.From(s),
            hold.Problem() is null ? hold : h, UrfMinutesValid(Int(UrfMinutesKey, 60)) ? Int(UrfMinutesKey, 60) : 60,
            PriceList.From(s)) { Urgent = UrgentRules.From(s), OfficeWindow = OfficeWindowFrom(s) };
    }

    /// <summary>v1.113: the office's hours of the day (<see cref="OfficeStartKey"/>); null = the panel's hours.</summary>
    public MinuteRange? OfficeWindow { get; init; }

    /// <summary>v1.113: the hours a service is offered from: an office one only inside <see cref="OfficeWindow"/>.</summary>
    public Schedule ScheduleFor(BookingService service, Schedule schedule) =>
        service.AtOffice && OfficeWindow is { } hours ? schedule.Within(hours) : schedule;

    /// <summary>B-23 as the panel has it now (TASK 06); the 1.4 values when it was not read.</summary>
    public PriceList Prices => PriceList ?? PriceList.Default;

    /// <summary>v1.33 (B-09): the urgent call-back's settings and the lawyer's and the manager's numbers.</summary>
    public UrgentRules Urgent { get; init; } = UrgentRules.Default;

    /// <summary>
    /// The service as it is booked now: its price from the panel (TASK 06) and, for an Urfi appointment, its length
    /// (<see cref="UrfMinutes"/>).
    /// </summary>
    public BookingService Fit(BookingService service) =>
        service with { Amount = Prices.For(service), Minutes = service.IsUrf ? UrfMinutes : service.Minutes };
}

/// <summary>
/// B-08 (1.13): how long a picked time waits for the receipt image. <see cref="Minutes"/>, or
/// <see cref="ShortMinutes"/> when the appointment starts within <see cref="ShortWithinHours"/>, and always
/// <see cref="GapMinutes"/> before it starts. A time whose hold would be shorter than
/// <see cref="ShortestHold"/> is not offered: the client could not pay in time.
/// </summary>
public sealed record HoldRules(int Minutes, int ShortMinutes, int ShortWithinHours, int GapMinutes)
{
    public static HoldRules Default { get; } = new(120, 60, 6, 15);

    public static TimeSpan ShortestHold { get; } = TimeSpan.FromMinutes(15);

    /// <summary>The worker reminds this long before the hold ends, when the hold is at least <see cref="RemindedHold"/> long.</summary>
    public const int ReminderBeforeMinutes = 30;

    public const int RemindedHold = 45;

    public DateTimeOffset Until(DateTimeOffset now, DateTimeOffset start)
    {
        var length = start - now < TimeSpan.FromHours(ShortWithinHours) ? ShortMinutes : Minutes;
        var until = now.AddMinutes(length);
        var latest = start.AddMinutes(-GapMinutes);
        return until < latest ? until : latest;
    }

    public bool Offerable(DateTimeOffset now, DateTimeOffset start) => Until(now, start) - now >= ShortestHold;

    /// <summary>The limits the panel accepts.</summary>
    public string? Problem() =>
        Minutes is < 15 or > 1440 ? "hold_minutes"
        : ShortMinutes < 15 || ShortMinutes > Minutes ? "hold_short_minutes"
        : ShortWithinHours is < 0 or > 72 ? "hold_short_within_hours"
        : GapMinutes is < 0 or > 240 ? "hold_gap_minutes"
        : null;
}

/// <summary>P1: the office's payment and address details, written from the panel.</summary>
public sealed record OfficeInfo(string InstaPay, string WalletNumber, string WalletProvider, string Address, string MapUrl,
    string MeetLink = "", string Phone = "")
{
    public const string InstaPayKey = "office.instapay";
    public const string WalletNumberKey = "office.wallet_number";
    public const string WalletProviderKey = "office.wallet_provider";
    public const string AddressKey = "office.address";
    public const string MapUrlKey = "office.map_url";
    public const string MeetLinkKey = "office.meet_link"; // 1.25: the lawyer's fixed Google Meet link
    public const string PhoneKey = "office.phone";        // 1.25: in the confirmation of a meeting at the office

    public static IReadOnlyList<string> Keys { get; } = [InstaPayKey, WalletNumberKey, WalletProviderKey, AddressKey, MapUrlKey, MeetLinkKey, PhoneKey];

    public static OfficeInfo From(HazemSettings s) =>
        new(s.Get(InstaPayKey), s.Get(WalletNumberKey), s.Get(WalletProviderKey), s.Get(AddressKey), s.Get(MapUrlKey), s.Get(MeetLinkKey), s.Get(PhoneKey));

    /// <summary>B-08: the confirmation names both ways to pay; without them it is not sent.</summary>
    public bool HasPayment => InstaPay.Length > 0 && WalletNumber.Length > 0;

    public string Wallet => WalletProvider.Length > 0 ? $"{WalletNumber} ({WalletProvider})" : WalletNumber;
}

/// <summary>A row of hazem.appointments, as the flow and the panel need it.</summary>
public sealed record AppointmentInfo(
    Guid Id, Guid PersonId, string Service, DateTimeOffset Start, DateTimeOffset End, string State, int Reschedules, int Amount,
    string? MatterType, DateTimeOffset? HoldUntil = null, string? CallApp = null)
{
    public const string PendingPayment = "pending_payment"; // 1.13: held until the receipt
    public const string Expired = "expired";                // 1.13: the hold's time ran out
    public const string Confirmed = "confirmed";
    public const string Completed = "completed";
    public const string NoShow = "no_show";
    public const string CancelledByClient = "cancelled_by_client";
    public const string CancelledByOffice = "cancelled_by_office";

    public BusyInterval Interval => new(Start, End);

    /// <summary>Held or confirmed: the client's booking that is still to come.</summary>
    public bool IsOpen => State is PendingPayment or Confirmed;
}

public enum BookStatus
{
    Held,       // 1.13: held until the receipt
    BookedPaid, // 1.13: confirmed at once, a receipt he already sent pays for it
    Exists,
    AlreadyBooked,
    HasHold,    // P3: one hold at a time
    Taken,
}

public sealed record BookOutcome(BookStatus Status, Guid? AppointmentId);

/// <summary>S-04 as the flow needs it. <see cref="ProofAt"/>: the first receipt («وقت الدفع», B-22).</summary>
public sealed record PaymentInfo(string State, int AmountDue, int? AmountReceived, DateTimeOffset? ProofAt)
{
    public const string Requested = "requested";
    public const string ProofReceived = "proof_received";
    public const string DuplicateSuspected = "duplicate_suspected";
    public const string Verified = "verified";
    public const string Partial = "partial";
    public const string NotReceived = "not_received";
    public const string RefundRequested = "refund_requested";
    public const string Refunded = "refunded";
}

/// <summary>A receipt image from the client (T-09: its place in storage only, never its content).</summary>
public sealed record ReceiptRequest(Guid PersonId, string Wamid, string Bucket, string Key, string Sha256, string? MimeType);

public enum ReceiptStatus
{
    None,          // nothing waits for a receipt
    Confirmed,     // the hold is confirmed
    ConfirmedLate, // the hold had run out, the time was still free: confirmed
    LateTaken,     // the hold had run out and the time was taken: kept for the next time he picks
    Received,      // a confirmed booking's (new) receipt
    OrderReceived, // TASK 10: a service order's receipt (the work starts after a person's review)
    Exists,        // the same message again
}

/// <summary>
/// <see cref="OrderId"/> and <see cref="OrderKind"/> (TASK 10): the receipt was for a service order, not a booking.
/// <see cref="Retimed"/> (v1.33, B-09): an urgent call set again at the first free moment from the receipt.
/// </summary>
public sealed record ReceiptOutcome(ReceiptStatus Status, Guid? AppointmentId, Guid? OrderId = null, string? OrderKind = null, bool Retimed = false);

public enum MoveStatus
{
    Moved,
    Exists,
    Taken,
    NotAllowed,
    NotFound,
}

public sealed record BookRequest(Guid Id, Guid PersonId, Guid? IntakeId, BookingService Service, DateTimeOffset Start, string TurnId,
    int BufferMinutes, string? MatterType, DateTimeOffset HoldUntil, string? CallApp = null);

public interface IBookingStore
{
    /// <summary>The week and the exceptions of the dates in [from, to].</summary>
    Task<Schedule> LoadScheduleAsync(DateOnly from, DateOnly to, CancellationToken ct);

    /// <summary>Appointments that close their time (confirmed, or held until the receipt) and overlap [from, to).</summary>
    Task<IReadOnlyList<AppointmentInfo>> TakenBetweenAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    /// <summary>The client's next open appointment (held or confirmed), if any.</summary>
    Task<AppointmentInfo?> UpcomingForAsync(Guid personId, DateTimeOffset now, CancellationToken ct);

    Task<AppointmentInfo?> FindAsync(Guid id, CancellationToken ct);

    Task<BookOutcome> BookAsync(BookRequest request, CancellationToken ct);

    Task<MoveStatus> MoveAsync(Guid id, DateTimeOffset start, DateTimeOffset end, string turnId, int bufferMinutes, CancellationToken ct);

    /// <summary>held or confirmed → <paramref name="state"/>; the calendar event goes. False when it was neither.</summary>
    Task<bool> CancelAsync(Guid id, string state, CancellationToken ct);

    /// <summary>
    /// B-05 (1.13): the booking a receipt image from this client would be for (none when it is for a service
    /// order, TASK 10). A hold whose time ran out comes back as such (<see cref="AppointmentInfo.Expired"/>):
    /// the desk checks its time before attaching.
    /// </summary>
    Task<AppointmentInfo?> ReceiptTargetAsync(Guid personId, DateTimeOffset now, CancellationToken ct);

    Task<ReceiptOutcome> AttachReceiptAsync(ReceiptRequest receipt, bool lateFree, int bufferMinutes, CancellationToken ct);

    /// <summary>
    /// v1.33 (B-09): an urgent call (held, its hold run out, or confirmed) to [start, end), off the slot grid; the SQL keeps it
    /// clear of the others with the buffer. Not the client's free change (B-15). False when the time is taken.
    /// </summary>
    Task<bool> RetimeUrgentAsync(Guid id, DateTimeOffset start, DateTimeOffset end, int bufferMinutes, CancellationToken ct);

    Task<PaymentInfo?> PaymentAsync(Guid appointmentId, CancellationToken ct);

    /// <summary>B-22: a refund is due; the amount, or null when no money came for it.</summary>
    Task<int?> RequestRefundAsync(Guid appointmentId, string reason, CancellationToken ct);

    /// <summary>
    /// TASK 12 (B-18): «هحضر ✅» for the confirmed appointment at <paramref name="start"/> (the calendar event shows it).
    /// False when it is no longer confirmed at that time.
    /// </summary>
    Task<bool> ConfirmAttendanceAsync(Guid appointmentId, DateTimeOffset start, CancellationToken ct);
}

/// <summary>The lawyer's calendar (T-14). Never throws: «unavailable» means Hazem offers nothing.</summary>
public interface IBusyCalendar
{
    Task<CalendarBusy> BusyAsync(DateTimeOffset from, DateTimeOffset to, HazemSettings settings, CancellationToken ct);
}

public sealed record CalendarBusy(bool Available, IReadOnlyList<BusyInterval> Busy, string? Problem = null)
{
    public static CalendarBusy Unavailable(string problem) => new(false, [], problem);
}

public sealed record FreeSlots(bool CalendarAvailable, IReadOnlyList<Slot> Slots);

/// <summary>Where the flow and the panel ask for free times and book (B-08, B-09, B-15).</summary>
public sealed class BookingDesk(IBookingStore store, IBusyCalendar calendar)
{
    public static TimeZoneInfo Zone => OfficeHours.Cairo;

    /// <summary>
    /// TASK 06 (B-20): the consultation hours in words, from the panel's default week (null when no day is open). v1.113: with
    /// the office's meetings' hours after them when <paramref name="office"/> makes those shorter.
    /// </summary>
    public async Task<string?> WeekHoursAsync(DateTimeOffset now, CancellationToken ct, MinuteRange? office = null)
    {
        var today = Today(now);
        return BookingWords.Hours((await store.LoadScheduleAsync(today, today, ct)).Weekly, office);
    }

    public async Task<FreeSlots> FindAsync(BookingSettings booking, HazemSettings settings, BookingService service, DateTimeOffset now,
        DateTimeOffset after, DateOnly? onlyDay, int limit, Guid? except, CancellationToken ct, bool holdCheck = true)
    {
        var rules = booking.Rules;
        service = booking.Fit(service);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);
        // One day asked (re-checking a time, the urgent path): only that day, and the buffer around it.
        var (first, last) = onlyDay is { } day ? (day, day) : (today, today.AddDays(rules.HorizonDays));
        var margin = TimeSpan.FromMinutes(rules.BufferMinutes);
        var from = Instant(first) - margin;
        var to = Instant(last.AddDays(1)) + margin;
        var busy = await calendar.BusyAsync(from, to, settings, ct);
        if (!busy.Available)
        {
            return new FreeSlots(false, []);
        }

        // v1.113: a meeting in the office (and an Urfi signing) only inside the office's hours of the day
        var schedule = booking.ScheduleFor(service, await store.LoadScheduleAsync(first, last, ct));
        var booked = (await store.TakenBetweenAsync(from, to, ct)).Where(a => a.Id != except).Select(a => a.Interval).ToList();
        // 1.13: a time too close to pay for in time is not offered (its hold would be under 15 minutes).
        // Only the first times of the day can be that close, so a second page is enough.
        var slots = new List<Slot>();
        var next = after;
        for (var page = 0; page < 2 && slots.Count < limit; page++)
        {
            var found = Availability.Find(schedule, rules, new SlotQuery(service.Minutes, next, service.IsUrgent, onlyDay, limit), booked, busy.Busy,
                now, Zone);
            slots.AddRange(found.Where(s => !holdCheck || booking.Hold.Offerable(now, s.Start)).Take(limit - slots.Count));
            if (found.Count < limit)
            {
                break;
            }

            next = found[^1].Start;
        }

        return new FreeSlots(true, slots);
    }

    /// <summary>B-08.3: the time is checked again (the calendar now, the panel's hours now), then booked atomically.</summary>
    public async Task<BookOutcome?> BookAsync(BookingSettings booking, HazemSettings settings, BookRequest request, DateTimeOffset now,
        CancellationToken ct)
    {
        request = request with { Service = booking.Fit(request.Service) }; // the Urfi length (booking.urf_minutes)
        if (!await StillFreeAsync(booking, settings, request.Service, request.Start, now, null, ct))
        {
            return null;
        }

        return await store.BookAsync(request, ct);
    }

    public async Task<MoveStatus> MoveAsync(BookingSettings booking, HazemSettings settings, AppointmentInfo appointment, DateTimeOffset start,
        string turnId, DateTimeOffset now, CancellationToken ct)
    {
        var service = booking.Fit(BookingService.ByCode(appointment.Service) ?? BookingService.PhoneVideo);
        if (!await StillFreeAsync(booking, settings, service, start, now, appointment.Id, ct, holdCheck: false))
        {
            return MoveStatus.Taken;
        }

        return await store.MoveAsync(appointment.Id, start, start.AddMinutes(service.Minutes), turnId, booking.Rules.BufferMinutes, ct);
    }

    private async Task<bool> StillFreeAsync(BookingSettings booking, HazemSettings settings, BookingService service, DateTimeOffset start,
        DateTimeOffset now, Guid? except, CancellationToken ct, bool holdCheck = true)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, Zone).DateTime);
        var found = await FindAsync(booking, settings, service, now, start.AddTicks(-1), day, 1, except, ct, holdCheck);
        return found.CalendarAvailable && found.Slots.Count == 1 && found.Slots[0].Start == start;
    }

    /// <summary>
    /// v1.33 (B-09): the first moment the lawyer is free for the urgent call from <paramref name="now"/>, over today and the
    /// next days up to the horizon (<see cref="Availability.FirstFree"/>). <paramref name="except"/>: the call itself.
    /// </summary>
    public async Task<UrgentFree> FirstFreeAsync(BookingSettings booking, HazemSettings settings, DateTimeOffset now, Guid? except,
        CancellationToken ct)
    {
        var rules = booking.Rules;
        var today = Today(now);
        var last = today.AddDays(rules.HorizonDays);
        var margin = TimeSpan.FromMinutes(rules.BufferMinutes);
        var from = Instant(today) - margin;
        var to = Instant(last.AddDays(1)) + margin;
        var busy = await calendar.BusyAsync(from, to, settings, ct);
        if (!busy.Available)
        {
            return new UrgentFree(false, null);
        }

        var schedule = await store.LoadScheduleAsync(today, last, ct);
        var booked = (await store.TakenBetweenAsync(from, to, ct)).Where(a => a.Id != except).Select(a => a.Interval).ToList();
        return new UrgentFree(true, Availability.FirstFree(schedule, rules, BookingService.Urgent.Minutes, booked, busy.Busy, now, Zone));
    }

    /// <summary>
    /// v1.33 (B-09): the urgent call held at the first free moment just found. Off the slot grid, so straight to the store:
    /// hazem.book_appointment still keeps it clear of the others (with the buffer) inside its lock.
    /// </summary>
    public Task<BookOutcome> BookUrgentAsync(BookingSettings booking, BookRequest request, CancellationToken ct) =>
        store.BookAsync(request with { Service = booking.Fit(request.Service) }, ct);

    /// <summary>
    /// B-05 (1.13): a receipt image. A hold whose time ran out is confirmed again only if its time is
    /// still free now (the calendar and the panel's hours, then the database inside the SQL function).
    /// v1.33 (B-09, <paramref name="urgentCall"/>): an urgent call's receipt books the first free moment from now instead.
    /// Null: nothing of this client waits for a receipt.
    /// </summary>
    public async Task<ReceiptOutcome?> ReceiptAsync(BookingSettings booking, HazemSettings settings, ReceiptRequest receipt, DateTimeOffset now,
        CancellationToken ct, bool urgentCall = false)
    {
        // The booking the receipt is for, if it is for one (TASK 10: it may be for a service order).
        var target = await store.ReceiptTargetAsync(receipt.PersonId, now, ct);
        if (urgentCall && target is { State: AppointmentInfo.PendingPayment or AppointmentInfo.Expired } call
            && BookingService.ByCode(call.Service) is { IsUrgent: true })
        {
            var urgent = await UrgentReceiptAsync(booking, settings, receipt, call, now, ct);
            return urgent.Status == ReceiptStatus.None ? null : urgent;
        }

        // v1.33 (B-09): a new receipt after «فيه مشكلة» (the payment not received): the call is set again from now, as the first.
        if (urgentCall && target is { State: AppointmentInfo.Confirmed } again && BookingService.ByCode(again.Service) is { IsUrgent: true }
            && await store.PaymentAsync(again.Id, ct) is { State: PaymentInfo.NotReceived })
        {
            var outcome2 = await store.AttachReceiptAsync(receipt, false, booking.Rules.BufferMinutes, ct);
            var free = await FirstFreeAsync(booking, settings, now, again.Id, ct);
            var minutes = booking.Fit(BookingService.Urgent).Minutes;
            var moved = outcome2.AppointmentId == again.Id && free.Start is { } s
                        && await store.RetimeUrgentAsync(again.Id, s, s.AddMinutes(minutes), booking.Rules.BufferMinutes, ct);
            return outcome2.Status == ReceiptStatus.None ? null : outcome2 with { Retimed = moved };
        }

        var lateFree = target is { State: AppointmentInfo.Expired }
                       && await StillFreeAsync(booking, settings, BookingService.ByCode(target.Service) ?? BookingService.PhoneVideo, target.Start, now,
                           target.Id, ct, holdCheck: false);
        var outcome = await store.AttachReceiptAsync(receipt, lateFree, booking.Rules.BufferMinutes, ct);
        return outcome.Status == ReceiptStatus.None ? null : outcome;
    }

    /// <summary>
    /// v1.33 (B-09): the receipt is attached as for any hold (the payment waits for the panel's review), and the call is set at
    /// the first free moment from now (never the grid's check: a late receipt is booked whenever a time is found). Its hold ran
    /// out: moved first, then confirmed at the new time. The calendar down: attached as it is, at its own time.
    /// </summary>
    private async Task<ReceiptOutcome> UrgentReceiptAsync(BookingSettings booking, HazemSettings settings, ReceiptRequest receipt,
        AppointmentInfo call, DateTimeOffset now, CancellationToken ct)
    {
        var free = await FirstFreeAsync(booking, settings, now, call.Id, ct);
        var minutes = booking.Fit(BookingService.Urgent).Minutes;
        var buffer = booking.Rules.BufferMinutes;
        if (call.State == AppointmentInfo.Expired)
        {
            var moved = free.Start is { } s && await store.RetimeUrgentAsync(call.Id, s, s.AddMinutes(minutes), buffer, ct);
            return await store.AttachReceiptAsync(receipt, moved, buffer, ct) with { Retimed = moved };
        }

        var outcome = await store.AttachReceiptAsync(receipt, false, buffer, ct);
        var retimed = outcome.Status == ReceiptStatus.Confirmed && outcome.AppointmentId == call.Id && free.Start is { } start
                      && await store.RetimeUrgentAsync(call.Id, start, start.AddMinutes(minutes), buffer, ct);
        return outcome with { Retimed = retimed };
    }

    public Task<PaymentInfo?> PaymentAsync(Guid appointmentId, CancellationToken ct) => store.PaymentAsync(appointmentId, ct);

    /// <summary>v1.40 (B-09): the panel's hours are open now (closed: the night or a day off, the lawyer is not working).</summary>
    public async Task<bool> OpenNowAsync(DateTimeOffset now, CancellationToken ct)
    {
        var today = Today(now);
        return Availability.IsOpen(await store.LoadScheduleAsync(today, today, ct), now, Zone);
    }

    /// <summary>
    /// v1.49: whether the panel's hours are open now and, when they are not, the next moment they open (within a week), for
    /// the offer's urgent line («خلال دقايق» by day, «أول ما مواعيد العمل تبدأ الساعة …» by night).
    /// </summary>
    public async Task<(bool Open, DateTimeOffset? Opens)> HoursNowAsync(DateTimeOffset now, CancellationToken ct)
    {
        var today = Today(now);
        var schedule = await store.LoadScheduleAsync(today, today.AddDays(7), ct);
        if (Availability.IsOpen(schedule, now, Zone))
        {
            return (true, null);
        }

        for (var day = today; day <= today.AddDays(7); day = day.AddDays(1))
        {
            foreach (var r in schedule.HoursOn(day).OrderBy(r => r.Start))
            {
                if (Availability.At(day, r.Start, Zone) is { } open && open > now)
                {
                    return (false, open);
                }
            }
        }

        return (false, null);
    }

    public Task<int?> RequestRefundAsync(Guid appointmentId, string reason, CancellationToken ct) => store.RequestRefundAsync(appointmentId, reason, ct);

    public Task<AppointmentInfo?> UpcomingForAsync(Guid personId, DateTimeOffset now, CancellationToken ct) =>
        store.UpcomingForAsync(personId, now, ct);

    public Task<AppointmentInfo?> FindAppointmentAsync(Guid id, CancellationToken ct) => store.FindAsync(id, ct);

    public Task<bool> CancelAsync(Guid id, string state, CancellationToken ct) => store.CancelAsync(id, state, ct);

    public Task<bool> ConfirmAttendanceAsync(Guid id, DateTimeOffset start, CancellationToken ct) => store.ConfirmAttendanceAsync(id, start, ct);

    /// <summary>The instant a Cairo date starts.</summary>
    public static DateTimeOffset Instant(DateOnly day) => Availability.At(day, 0, Zone) ?? Availability.At(day, 60, Zone)!.Value;

    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);
}

/// <summary>
/// The ids carried by the WhatsApp buttons and list rows (≤ 200 characters). Hazem reads them without
/// the AI: «bk:m:pv» the kind of consultation, «bk:s:pv:1793000000» a time, «bk:n:…» more times,
/// «bk:r:id» change, «bk:t:id:…» the new time, «bk:u:id:…» more new times, «bk:c:id» cancel,
/// «bk:f:id» refund. TASK 12 (B-18), the reminder's: «bk:a:id:start» I will come, «bk:e:id» change or cancel.
/// 1.25 (B-23): «bk:v:ft» where the lawyer calls, carried on by the times of that list («bk:s:pv:1793000000:ft»).
/// </summary>
public sealed record BookingChoice(char Kind, BookingService? Service, Guid? AppointmentId, DateTimeOffset? At, string? App = null)
{
    public const string Prefix = "bk:";

    public static string Mode(BookingService s) => $"bk:m:{s.Short}";

    public static string Call(string app) => $"bk:v:{CallApp.Short(app)}";

    public static string Pick(BookingService s, DateTimeOffset at, string? app = null) => $"bk:s:{s.Short}:{at.ToUnixTimeSeconds()}{AppPart(app)}";

    public static string More(BookingService s, DateTimeOffset after, string? app = null) => $"bk:n:{s.Short}:{after.ToUnixTimeSeconds()}{AppPart(app)}";

    private static string AppPart(string? app) => app is null ? "" : ":" + CallApp.Short(app);

    public static string Change(Guid id) => $"bk:r:{id:N}";

    public static string MoveTo(Guid id, DateTimeOffset at) => $"bk:t:{id:N}:{at.ToUnixTimeSeconds()}";

    public static string MoreMoves(Guid id, DateTimeOffset after) => $"bk:u:{id:N}:{after.ToUnixTimeSeconds()}";

    public static string Cancel(Guid id) => $"bk:c:{id:N}";

    public static string Refund(Guid id) => $"bk:f:{id:N}";

    public static BookingChoice? Parse(string? id)
    {
        if (id is null || !id.StartsWith(Prefix, StringComparison.Ordinal) || id.Length > 200)
        {
            return null;
        }

        var p = id.Split(':');
        if (p.Length < 3 || p[1].Length != 1)
        {
            return null;
        }

        var kind = p[1][0];
        DateTimeOffset? At(string s) => long.TryParse(s, out var v) && v is > 1_600_000_000 and < 4_000_000_000 ? DateTimeOffset.FromUnixTimeSeconds(v) : null;
        Guid? Id(string s) => Guid.TryParseExact(s, "N", out var g) ? g : null;
        return kind switch
        {
            'm' when p.Length == 3 && BookingService.ByCode(p[2]) is { } s => new(kind, s, null, null),
            'v' when p.Length == 3 && CallApp.ByShort(p[2]) is { } app => new(kind, BookingService.PhoneVideo, null, null, app),
            's' or 'n' when p.Length == 4 && BookingService.ByCode(p[2]) is { } s && At(p[3]) is { } at => new(kind, s, null, at),
            's' or 'n' when p.Length == 5 && BookingService.ByCode(p[2]) is { } s && At(p[3]) is { } at && CallApp.ByShort(p[4]) is { } app
                => new(kind, s, null, at, app),
            'r' or 'c' or 'f' or 'e' when p.Length == 3 && Id(p[2]) is { } g => new(kind, null, g, null),
            't' or 'u' or 'a' when p.Length == 4 && Id(p[2]) is { } g && At(p[3]) is { } at => new(kind, null, g, at),
            _ => null,
        };
    }
}

/// <summary>
/// v1.30 (B-01.3): a row of the services list («sv:case»…), read without the AI. Each is the classification the AI would
/// have given the service's name, so the service's own flow answers it; «sv:tell» asks the client to tell his matter.
/// </summary>
public sealed record ServiceRow(string Code, Classification? AsClassification)
{
    public const string Prefix = "sv:";
    public const string Consult = "consult";
    public const string Urgent = "urgent";
    public const string Case = "case";
    public const string Review = "review";
    public const string Drafting = "draft";
    public const string Notice = "notice";
    public const string Opinion = "opinion";
    public const string Urf = "urf";
    public const string Tell = "tell";

    /// <summary>v1.32 (B-01.1): the welcome's «خدمات المكتب» button: the services list itself.</summary>
    public const string Menu = "menu";

    /// <summary>v1.39 (TASK 16): «أكلم حد من المكتب» under repeat_choice: as «عايز أكلم حد».</summary>
    public const string Human = "human";

    /// <summary>
    /// v1.116: «📁 أنا موكل حالي», the welcome's third button and the listed client's: the office at once, as his matter.
    /// </summary>
    public const string Client = "client";

    public bool IsTell => Code == Tell;

    public bool IsMenu => Code == Menu;

    public bool IsClient => Code == Client;

    public static string Id(string code) => Prefix + code;

    public static ServiceRow? Parse(string? id)
    {
        if (id is null || !id.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        static Classification As(Intent intent, Service? service) =>
            new(intent, service, ConsultationMode.Unknown, null, 1, null, null);
        var code = id[Prefix.Length..];
        Classification? c = code switch
        {
            Consult => As(Intent.ConsultationRequest, null),
            Urgent => As(Intent.ServiceByName, Service.ConsultationUrgent),
            Case => As(Intent.ServiceByName, Service.CaseRepresentation),
            Review => As(Intent.ServiceByName, Service.DocumentReview),
            Drafting => As(Intent.ServiceByName, Service.ContractDrafting),
            Notice => As(Intent.ServiceByName, Service.FormalNotice),
            Opinion => As(Intent.ServiceByName, Service.WrittenOpinion),
            Urf => As(Intent.ServiceByName, Service.UrfUnclear),
            Human => As(Intent.HumanRequest, null),
            Client => As(Intent.ExistingMatter, null),
            Tell => null,
            _ => null,
        };
        return c is null && code is not (Tell or Menu) ? null : new ServiceRow(code, c);
    }

    /// <summary>The last row pressed in the turn, if it is one of the services list.</summary>
    public static ServiceRow? In(Turn turn) =>
        Parse(turn.Messages.LastOrDefault(m => m.Interactive?.Id is not null)?.Interactive?.Id);
}

/// <summary>Days and times as Hazem writes them (the API has no culture data: written here).</summary>
public static class BookingWords
{
    private static readonly string[] Days = ["الأحد", "الاتنين", "التلات", "الأربع", "الخميس", "الجمعة", "السبت"];

    /// <summary>The weekday as Hazem and the office's e-mails write it.</summary>
    public static string DayName(DayOfWeek day) => Days[(int)day];

    /// <summary>The Egyptian week, Saturday first.</summary>
    private static readonly DayOfWeek[] Week =
        [DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    /// <summary>
    /// TASK 06 (B-20): the consultation hours from the panel's default week, in Hazem's words: «كل يوم من 10:00 ص لـ 12 بالليل»,
    /// or «السبت لـ الخميس من 10:00 ص لـ 6:00 م، والجمعة إجازة». Null when no day is open (nothing to say yet).
    /// </summary>
    public static string? WeekHours(WeeklyHours week)
    {
        string? Ranges(DayOfWeek d) => week.On(d) is { Count: > 0 } r
            ? string.Join(" ومن ", r.Select(x => $"{Minute(x.Start)} لـ {Minute(x.End)}"))
            : null;

        var days = Week.Select(d => (Day: d, Hours: Ranges(d))).ToList();
        if (days.All(d => d.Hours is null))
        {
            return null;
        }

        if (days.All(d => d.Hours == days[0].Hours))
        {
            return $"كل يوم من {days[0].Hours}";
        }

        var parts = new List<string>();
        for (var i = 0; i < days.Count;)
        {
            var j = i;
            while (j + 1 < days.Count && days[j + 1].Hours == days[i].Hours)
            {
                j++;
            }

            var when = i == j ? DayName(days[i].Day) : $"{DayName(days[i].Day)} لـ {DayName(days[j].Day)}";
            parts.Add(days[i].Hours is { } h ? $"{when} من {h}" : $"{when} إجازة");
            i = j + 1;
        }

        return string.Join("، و", parts);
    }

    /// <summary>
    /// v1.113 (the owner, 2026-11-14): the consultation hours, then the office's meetings when they keep shorter hours:
    /// «كل يوم من 10:00 ص لـ 12 بالليل، والمقابلات في المكتب من 10:00 ص لـ 8:00 م» («كل يوم» is said once).
    /// </summary>
    public static string? Hours(WeeklyHours week, MinuteRange? office)
    {
        if (WeekHours(week) is not { } all || office is not { } window || WeekHours(week.Within(window)) is not { } meetings || meetings == all)
        {
            return WeekHours(week);
        }

        const string everyDay = "كل يوم ";
        var said = all.StartsWith(everyDay, StringComparison.Ordinal) && meetings.StartsWith(everyDay, StringComparison.Ordinal)
            ? meetings[everyDay.Length..]
            : meetings;
        return $"{all}، والمقابلات في المكتب {said}";
    }

    /// <summary>A minute of the day as Hazem says it: «10:00 ص»، «6:30 م»، «12 الضهر»، «12 بالليل».</summary>
    private static string Minute(int minute) => minute switch
    {
        0 or 1440 => "12 بالليل",
        720 => "12 الضهر",
        _ => $"{(minute / 60 % 12 == 0 ? 12 : minute / 60 % 12)}:{minute % 60:00} {(minute < 720 ? "ص" : "م")}",
    };

    /// <summary>
    /// v1.115: a minute of the day as the office's hours are said to a client: «10 الصبح»، «2 الضهر»، «5:30 العصر»، «8 بالليل»,
    /// «12 بالليل».
    /// </summary>
    public static string Clock(int minute)
    {
        var m = ((minute % 1440) + 1440) % 1440;
        var (hour, min) = (m / 60, m % 60);
        var h12 = hour % 12 == 0 ? 12 : hour % 12;
        var part = hour switch { >= 5 and < 12 => "الصبح", >= 12 and < 15 => "الضهر", >= 15 and < 18 => "العصر", _ => "بالليل" };
        return min == 0 ? $"{h12} {part}" : $"{h12}:{min:00} {part}";
    }

    /// <summary>«النهارده»، «بكرة»، or «الخميس 29/10».</summary>
    public static string Day(DateTimeOffset at, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(at, BookingDesk.Zone);
        var day = DateOnly.FromDateTime(local.DateTime);
        var today = BookingDesk.Today(now);
        return day == today ? "النهارده" : day == today.AddDays(1) ? "بكرة" : $"{Days[(int)local.DayOfWeek]} {local.Day}/{local.Month}";
    }

    /// <summary>TASK 12: a date as a reminder writes it after «بكرة»: always «الخميس 29/10», never a relative word.</summary>
    public static string Date(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, BookingDesk.Zone);
        return $"{Days[(int)local.DayOfWeek]} {local.Day}/{local.Month}";
    }

    /// <summary>An amount as Hazem writes it: «1,000».</summary>
    public static string Money(int pounds) => pounds.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A hold's end as the client reads it after «قبل الساعة»: «4:30 م النهارده», «10:15 ص بكرة».</summary>
    public static string Deadline(DateTimeOffset at, DateTimeOffset now) => $"{Time(at)} {Day(at, now)}";

    /// <summary>«6:15 م».</summary>
    public static string Time(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, BookingDesk.Zone);
        var hour = local.Hour % 12 == 0 ? 12 : local.Hour % 12;
        return $"{hour}:{local.Minute:00} {(local.Hour < 12 ? "ص" : "م")}";
    }

    /// <summary>A list row: «الخميس 29/10 6:15 م» (≤ 24 characters).</summary>
    public static string Row(DateTimeOffset at, DateTimeOffset now) => $"{Day(at, now)} {Time(at)}";
}
