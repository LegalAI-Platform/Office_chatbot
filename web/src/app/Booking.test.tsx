import { QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { createMemoryRouter, RouterProvider } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Me } from "../shared/api/types";
import { makeQueryClient, routes } from "./App";

// TASK 08 (DECISIONS v1.12, B-24): the «المواعيد» screen.
const staff: Me = {
  id: "u1", username: "u", display_name: "ياسمين", email: "u@example.test", role: "staff",
  permissions: ["tasks.view_own", "tasks.update", "account.self", "schedule.manage"], must_change_password: false, two_factor: false,
  two_factor_required: false, avatar_at: null,
};
const manager: Me = { ...staff, id: "u2", display_name: "حازم", role: "manager", permissions: [...staff.permissions, "office.manage"] };
const settings = { enabled: true, buffer_minutes: 10, min_notice_hours: 2, horizon_days: 14, max_per_day: null, slot_step_minutes: 15, offer_count: 4, calendar_id: "lawyer@example.test", calendar_key: true, texts_approved: true, hold_minutes: 120, hold_short_minutes: 60, hold_short_within_hours: 6, hold_gap_minutes: 15 };
const day = (d: string, over: object = {}) => ({ day: d, status: "open", hours: [{ start: 600, end: 1440 }], bookings: 0, exceptions: [], ...over });
const month = Array.from({ length: 30 }, (_, i) => day(`2026-11-${String(i + 1).padStart(2, "0")}`, i === 19 ? { bookings: 1 } : {}));
const appointment = { id: "a1", service: "consultation_phone_video", start: "2026-11-20T10:00:00Z", end: "2026-11-20T10:15:00Z", state: "confirmed", name: "محمد أحمد علي حسن", wa_id: "201000000091", matter_type: null, reschedules: 0, calendar: "synced", hold_until: null, payment: "proof_received", attending: false, reminders: [], call_app: "facetime" };

type Answer = { status?: number; body?: unknown };

function serve(table: Record<string, Answer | Answer[]>) {
  const calls: { method: string; path: string; body: unknown }[] = [];
  vi.spyOn(globalThis, "fetch").mockImplementation(async (url, init) => {
    const path = String(url).replace("/api/panel", "").split("?")[0]!;
    const method = init?.method ?? "GET";
    calls.push({ method, path, body: init?.body ? JSON.parse(String(init.body)) : undefined });
    if (path === "/auth/csrf") return Response.json({ token: "t" });
    const entry = table[`${method} ${path}`];
    const a = (Array.isArray(entry) ? entry.shift() : entry)
      ?? (path === "/booking/settings" ? { body: settings } : path === "/booking/changes" ? { body: [] } : path === "/booking/month" ? { body: month }
        : path === "/booking/preview" ? { body: { calendar: "ok", slots: [] } } : path === "/dashboard" || path === "/alerts" ? { body: { unread: 0, items: [], overdue: 0 } }
          : { status: 404, body: { error: "not_found" } });
    const status = a.status ?? 200;
    return status === 204 || a.body === undefined ? new Response(null, { status }) : Response.json(a.body, { status });
  });
  return calls;
}

function renderAt(path: string) {
  render(<QueryClientProvider client={makeQueryClient()}><RouterProvider router={createMemoryRouter(routes, { initialEntries: [path] })} /></QueryClientProvider>);
}

afterEach(() => {
  vi.useRealTimers();
  cleanup();
  vi.restoreAllMocks();
});

describe("TASK 08 booking", () => {
  it("closing a day with a booking asks first, then sends confirm", async () => {
    // the panel's clock on a day before the 20th: the calendar opens on November and the 20th can still be changed
    vi.useFakeTimers({ toFake: ["Date"] });
    vi.setSystemTime(new Date("2026-11-05T10:00:00Z"));
    const calls = serve({
      "GET /auth/me": { body: staff },
      "POST /booking/exceptions": [
        { status: 409, body: { error: "has_bookings", appointments: [appointment] } },
        { body: { cancelled: 1, not_told: 0 } },
      ],
    });
    renderAt("/appointments");
    fireEvent.click(await screen.findByRole("gridcell", { name: /2026-11-20/ }));
    fireEvent.click(await screen.findByRole("button", { name: "تعديل هذا اليوم" }));
    const dialog = await screen.findByRole("dialog", { name: /تعديل/ });
    fireEvent.click(within(dialog).getByRole("button", { name: "حفظ" }));
    const ask = await screen.findByRole("alertdialog", { name: "توجد حجوزات" });
    expect(within(ask).getByText(/محمد أحمد علي حسن/)).toBeTruthy();
    fireEvent.click(within(ask).getByRole("button", { name: "متابعة وإبلاغ العملاء" }));
    expect(await screen.findByText(/عدد الحجوزات الملغاة: 1/)).toBeTruthy();
    const posts = calls.filter((c) => c.method === "POST" && c.path === "/booking/exceptions").map((c) => c.body as { confirm: boolean; kind: string; day: string });
    expect(posts.map((b) => [b.day, b.kind, b.confirm])).toEqual([["2026-11-20", "closed_day", false], ["2026-11-20", "closed_day", true]]);
  });

  it("the default week: a day off and two ranges are saved as minutes", async () => {
    const week = [0, 1, 2, 3, 4, 5, 6].map((w) => ({ weekday: w, ranges: [{ start: 600, end: 1440 }] }));
    const calls = serve({ "GET /auth/me": { body: staff }, "GET /booking/week": { body: week }, "PUT /booking/week": { body: { cancelled: 0, not_told: 0 } } });
    renderAt("/appointments/settings");
    expect((await screen.findByRole("tab", { name: "ساعات العمل" })).getAttribute("aria-selected")).toBe("true");
    const friday = (await screen.findByText("الجمعة")).closest("li")!;
    fireEvent.click(within(friday).getByRole("button", { name: "إزالة الفترة" }));
    expect(within(friday).getByText("إجازة")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("نهاية فترة 1 يوم السبت"), { target: { value: "840" } });
    fireEvent.click(screen.getByRole("button", { name: "حفظ الأسبوع" }));
    await vi.waitFor(() => expect(calls.some((c) => c.method === "PUT")).toBe(true));
    const sent = calls.find((c) => c.method === "PUT")!.body as { days: { weekday: number; ranges: { start: number; end: number }[] }[] };
    expect(sent.days.find((d) => d.weekday === 5)!.ranges).toEqual([]);
    expect(sent.days.find((d) => d.weekday === 6)!.ranges).toEqual([{ start: 600, end: 840 }]);
  });

  // TASK 12 (B-18): each appointment's reminders and «هحضر ✅», and tomorrow's that are not confirmed yet.
  it("the bookings show the reminders, who will come, and tomorrow's unconfirmed", async () => {
    const tomorrow = new Date(Date.now() + 86_400_000).toISOString();
    const sent = { kind: "day_before", state: "sent", due_at: tomorrow, sent_at: tomorrow, channel: "template", skip_reason: null, error_code: null };
    const later = { kind: "two_hours", state: "skipped", due_at: null, sent_at: null, channel: null, skip_reason: "too_close", error_code: null };
    serve({
      "GET /auth/me": { body: staff },
      "GET /booking/appointments": { body: [
        { ...appointment, id: "a1", start: tomorrow, attending: true, reminders: [sent, later] },
        { ...appointment, id: "a2", name: "سارة محمد علي حسن", start: tomorrow, attending: false, reminders: [{ ...sent, state: "failed", channel: null }] },
      ] },
    });
    renderAt("/appointments");
    fireEvent.click(await screen.findByRole("button", { name: "كل المواعيد" }));
    expect((await screen.findByText(/لم يؤكد الحضور/)).closest("p")!.textContent).toMatch(/غدًا: موعدان، لم يؤكد الحضور: 1/);
    const first = screen.getAllByText(/محمد أحمد علي حسن/).map((e) => e.closest("li")).find(Boolean)!; // the row, not «الموعد التالي»
    expect(within(first).getByText("أكّد حضوره ✅")).toBeTruthy();
    expect(within(first).getByText(/تذكير قبل الموعد بيوم: تم الإرسال ✓ \(قالب واتساب\)/)).toBeTruthy();
    expect(within(first).getByText(/تذكير قبل الموعد بساعتين: لم يُرسل: الوقت قريب جدًا من الموعد/)).toBeTruthy();
    const second = screen.getAllByText(/سارة محمد علي حسن/).map((e) => e.closest("li")).find(Boolean)!;
    expect(within(second).queryByText("أكّد حضوره ✅")).toBeNull();
    expect(within(second).getByText(/لم يصل ✗/)).toBeTruthy();
  });

  // PR #14's ideas: the counts, the next appointment, the search, the kind filter and what to look at on a booking.
  it("the bookings page counts, shows the next one, searches, filters and says what to look at", async () => {
    const soon = new Date(Date.now() + 3 * 3_600_000).toISOString();
    const soonEnd = new Date(Date.now() + 3 * 3_600_000 + 15 * 60_000).toISOString();
    const passed = new Date(Date.now() - 3 * 3_600_000).toISOString();
    const passedEnd = new Date(Date.now() - 3 * 3_600_000 + 30 * 60_000).toISOString();
    serve({
      "GET /auth/me": { body: staff },
      "GET /booking/appointments": { body: [
        { ...appointment, id: "a1", start: soon, end: soonEnd, payment: "proof_received", calendar: "synced" },
        { ...appointment, id: "a2", name: "سارة محمد علي حسن", wa_id: "201000000077", service: "consultation_office", start: passed, end: passedEnd, payment: "verified", calendar: "synced" },
      ] },
    });
    renderAt("/appointments");
    fireEvent.click(await screen.findByRole("button", { name: "كل المواعيد" }));
    expect(await screen.findByText("الموعد التالي")).toBeTruthy(); // the data is in
    const tiles = screen.getByRole("region", { name: "ملخص الحجوزات" });
    expect(within(tiles).getByText("تحويلات في انتظار المراجعة").previousElementSibling!.textContent).toBe("1");
    const first = screen.getAllByText(/محمد أحمد علي حسن/).map((e) => e.closest("li")).find(Boolean)!;
    expect(within(first).getByText(/التحويل في انتظار المراجعة/)).toBeTruthy();
    expect(within(first).getByText(/بعد 3 ساعات/)).toBeTruthy();
    const second = screen.getAllByText(/سارة محمد علي حسن/).map((e) => e.closest("li")).find(Boolean)!;
    expect(within(second).getByText(/انتهى وقته: سجّل «تم» أو «لم يحضر»/)).toBeTruthy();

    fireEvent.change(screen.getByPlaceholderText("ابحث بالاسم أو الرقم"), { target: { value: "0077" } });
    expect(screen.queryAllByText(/محمد أحمد علي حسن/).filter((e) => e.closest("li"))).toHaveLength(0);
    fireEvent.change(screen.getByPlaceholderText("ابحث بالاسم أو الرقم"), { target: { value: "" } });
    fireEvent.click(screen.getByRole("button", { name: "في المكتب" }));
    expect(screen.queryAllByText(/محمد أحمد علي حسن/).filter((e) => e.closest("li"))).toHaveLength(0);
    expect(screen.getAllByText(/سارة محمد علي حسن/).filter((e) => e.closest("li"))).toHaveLength(1);
  });

  // More of PR #14's ideas: the calendar opens on today with its bookings, «انسخ» next to the number, the week's hours.
  it("the calendar opens on today with its bookings, the number copies, and the week shows its hours", async () => {
    const today = new Intl.DateTimeFormat("en-CA", { timeZone: "Africa/Cairo" }).format(new Date());
    const soon = new Date(Date.now() + 60 * 60_000).toISOString();
    const write = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText: write }, configurable: true });
    const week = [0, 1, 2, 3, 4, 5, 6].map((w) => ({ weekday: w, ranges: w === 5 ? [] : [{ start: 600, end: 1080 }] }));
    serve({
      "GET /auth/me": { body: staff },
      "GET /booking/month": { body: [day(today, { bookings: 1 })] },
      "GET /booking/appointments": { body: [{ ...appointment, start: soon, end: soon }] },
      "GET /booking/week": { body: week },
    });
    renderAt("/appointments");
    const list = await screen.findByRole("region", { name: "حجوزات اليوم" });
    expect(await within(list).findByText(/محمد أحمد علي حسن/)).toBeTruthy();
    fireEvent.click(within(list).getByRole("button", { name: /انسخ الرقم/ }));
    await vi.waitFor(() => expect(write).toHaveBeenCalledWith("+201000000091"));
    expect(await screen.findByText("تم نسخ الرقم")).toBeTruthy();

    fireEvent.click(screen.getByRole("link", { name: "إعدادات المواعيد" }));
    expect((await screen.findByText("في الأسبوع")).textContent).toContain("48 ساعة"); // 6 days × 8 hours
    expect(within((await screen.findByText("السبت")).closest("li")!).getByText("8 ساعات")).toBeTruthy();
  });

  it("the page's view, the bookings' filter and the settings' section live in the address", async () => {
    serve({ "GET /auth/me": { body: staff }, "GET /booking/appointments": { body: [appointment] } });
    renderAt("/appointments?show=all&kind=office");
    expect((await screen.findByRole("button", { name: "كل المواعيد" })).getAttribute("aria-pressed")).toBe("true");
    expect((await screen.findByRole("button", { name: "في المكتب" })).getAttribute("aria-pressed")).toBe("true");
    cleanup();
    renderAt("/appointments/settings?section=booking");
    expect((await screen.findByRole("tab", { name: "الحجز من واتساب" })).getAttribute("aria-selected")).toBe("true");
    expect(await screen.findByLabelText("يحجز حازم المواعيد عبر واتساب")).toBeTruthy();
  });

  it("the daily screen has no tabs, and the day is changed from «تعديل هذا اليوم» in a window", async () => {
    const today = new Intl.DateTimeFormat("en-CA", { timeZone: "Africa/Cairo" }).format(new Date());
    serve({ "GET /auth/me": { body: staff }, "GET /booking/month": { body: [day(today)] }, "GET /booking/appointments": { body: [] } });
    renderAt("/appointments");
    expect(await screen.findByRole("grid", { name: "أيام الشهر" })).toBeTruthy();
    expect(screen.queryByRole("tablist")).toBeNull();
    expect(screen.queryByRole("radio", { name: "إغلاق اليوم بالكامل" })).toBeNull(); // not on the page itself
    expect(screen.getByRole("link", { name: "إعدادات المواعيد" }).getAttribute("href")).toBe("/appointments/settings");
    fireEvent.click(await screen.findByRole("button", { name: "تعديل هذا اليوم" }));
    const dialog = await screen.findByRole("dialog", { name: /تعديل/ });
    expect(within(dialog).getByRole("radio", { name: "إغلاق اليوم بالكامل" })).toBeTruthy();
    expect(within(dialog).getByRole("radio", { name: "إغلاق جزء من اليوم" })).toBeTruthy();
    expect(within(dialog).getByRole("radio", { name: "ساعات مختلفة لهذا اليوم" })).toBeTruthy();
    expect(within(dialog).getByLabelText("السبب (للمكتب فقط)")).toBeTruthy();
    fireEvent.keyDown(dialog, { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "تعديل هذا اليوم" }));
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "إغلاق" }));
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("«تراجع» says what the last change was and asks first; «لا، اتركه كما هو» leaves no error behind", async () => {
    const week = [0, 1, 2, 3, 4, 5, 6].map((w) => ({ weekday: w, ranges: [{ start: 600, end: 1440 }] }));
    const calls = serve({
      "GET /auth/me": { body: staff }, "GET /booking/week": { body: week },
      "GET /booking/changes": { body: [{ id: 1, at: "2026-11-01T10:00:00Z", what: "office", by: "حازم", undone: false }] },
      "POST /booking/undo": { status: 403, body: { error: "office_forbidden" } },
      "PUT /booking/week": { status: 409, body: { error: "has_bookings", appointments: [appointment] } },
    });
    renderAt("/appointments/settings");
    expect(await screen.findByText(/آخر تعديل: بيانات المكتب · حازم/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "تراجع" }));
    const sure = await screen.findByRole("alertdialog");
    expect(calls.some((c) => c.path === "/booking/undo")).toBe(false); // nothing sent before «نعم»
    fireEvent.click(within(sure).getByRole("button", { name: "نعم، استعِده" }));
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(calls.filter((c) => c.path === "/booking/undo")).toHaveLength(1);

    // a period ending at midnight offers no «+ فترة» after it
    expect(within((await screen.findByText("السبت")).closest("li")!).queryByRole("button", { name: "+ فترة" })).toBeNull();
    fireEvent.change(screen.getByLabelText("نهاية فترة 1 يوم السبت"), { target: { value: "840" } });
    expect(within(screen.getByText("السبت").closest("li")!).getByRole("button", { name: "+ فترة" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "حفظ الأسبوع" }));
    fireEvent.click(within(await screen.findByRole("alertdialog", { name: "توجد حجوزات" })).getByRole("button", { name: "لا، اتركه كما هو" }));
    expect(screen.queryByRole("alertdialog", { name: "توجد حجوزات" })).toBeNull();
    expect(screen.getAllByRole("alert")).toHaveLength(1); // only the undo's, the week's error is gone
  });

  it("a staff member sees the calendar's email but cannot change it", async () => {
    serve({ "GET /auth/me": { body: staff } });
    renderAt("/appointments/settings?section=booking");
    expect((await screen.findByLabelText("البريد الإلكتروني لتقويم المستشار (Google)") as HTMLInputElement).readOnly).toBe(true);
    cleanup();
    vi.restoreAllMocks();
    serve({ "GET /auth/me": { body: manager }, "GET /booking/week": { body: [] } });
    renderAt("/appointments/settings?section=booking");
    expect((await screen.findByLabelText("البريد الإلكتروني لتقويم المستشار (Google)") as HTMLInputElement).readOnly).toBe(false);
  });

  it("«تم» and «لم يحضر» only once the appointment started, and each asks first; a past day can't be changed", async () => {
    const today = new Intl.DateTimeFormat("en-CA", { timeZone: "Africa/Cairo" }).format(new Date());
    const started = new Date(Date.now() - 5 * 60_000).toISOString();
    const later = new Date(Date.now() + 2 * 3_600_000).toISOString();
    const calls = serve({
      "GET /auth/me": { body: staff },
      "GET /booking/month": { body: [day("2020-01-01"), day(today)] },
      "GET /booking/appointments": { body: [
        { ...appointment, id: "a1", start: started, end: later },
        { ...appointment, id: "a2", name: "سارة محمد علي حسن", start: later, end: later },
      ] },
      "POST /booking/appointments/a1/state": { status: 204 },
    });
    renderAt("/appointments");
    const list = await screen.findByRole("region", { name: "حجوزات اليوم" });
    const now = (await within(list).findByText(/محمد أحمد علي حسن/)).closest("li")!;
    const ahead = within(list).getByText(/سارة محمد علي حسن/).closest("li")!;
    expect(within(ahead).queryByRole("button", { name: /^تم$/ })).toBeNull();
    expect(within(ahead).queryByRole("button", { name: /لم يحضر/ })).toBeNull();
    fireEvent.click(within(now).getByRole("button", { name: /^تم$/ }));
    const sure = await screen.findByRole("alertdialog");
    expect(calls.some((c) => c.path.endsWith("/state"))).toBe(false);
    fireEvent.click(within(sure).getByRole("button", { name: "نعم، تم" }));
    await vi.waitFor(() => expect(calls.find((c) => c.path === "/booking/appointments/a1/state")?.body).toEqual({ state: "completed" }));

    expect(screen.getByRole("button", { name: "تعديل هذا اليوم" })).toBeTruthy(); // today
    fireEvent.click(screen.getByRole("gridcell", { name: /2020-01-01/ }));
    expect(await screen.findByRole("heading", { level: 2, name: /يناير/ })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "تعديل هذا اليوم" })).toBeNull(); // a past day
  });

  it("the settings page: three sections for a manager, the office's payment details hidden from a staff member", async () => {
    serve({ "GET /auth/me": { body: manager }, "GET /booking/week": { body: [] }, "GET /office": { body: { instapay: "hazem@instapay", wallet_number: "", wallet_provider: "", address: "", map_url: "", meet_link: null, phone: null, lawyer_whatsapp: null, manager_whatsapp: null } } });
    renderAt("/appointments/settings");
    const menu = await screen.findByRole("tablist", { name: "أقسام الإعدادات" });
    expect(within(menu).getAllByRole("tab").map((t) => t.textContent)).toEqual(["ساعات العمل", "الحجز من واتساب", "بيانات المكتب والدفع"]);
    fireEvent.click(within(menu).getByRole("tab", { name: "بيانات المكتب والدفع" }));
    expect(((await screen.findByLabelText("عنوان InstaPay")) as HTMLInputElement).value).toBe("hazem@instapay");
    expect(screen.getByRole("link", { name: "العودة إلى المواعيد" }).getAttribute("href")).toBe("/appointments");
    cleanup();
    vi.restoreAllMocks();

    serve({ "GET /auth/me": { body: staff }, "GET /booking/week": { body: [] } });
    renderAt("/appointments/settings?section=office");
    const staffMenu = await screen.findByRole("tablist", { name: "أقسام الإعدادات" });
    expect(within(staffMenu).getByRole("tab", { name: "الحجز من واتساب" })).toBeTruthy();
    expect(within(staffMenu).queryByRole("tab", { name: "بيانات المكتب والدفع" })).toBeNull();
    expect(within(staffMenu).getByRole("tab", { name: "ساعات العمل" }).getAttribute("aria-selected")).toBe("true");
  });
});

// 0078 (branch nehad): «حجز جديد» from the panel
describe("a booking from the panel", () => {
  const slot = "2026-11-06T15:00:00Z"; // 5:00 م Cairo
  const slot2 = "2026-11-06T15:30:00Z";
  const prices = [{ key: "price.phone_video", name: "x", value: 600, default: 500 }, { key: "price.office", name: "x", value: 1000, default: 1000 }];

  it("books a paid consultation at a free time picked on the day, and sends who, what, when and how it was paid", async () => {
    vi.useFakeTimers({ toFake: ["Date"] });
    vi.setSystemTime(new Date("2026-11-05T10:00:00Z"));
    const calls = serve({
      "GET /auth/me": { body: staff },
      "GET /booking/month": { body: month },
      "GET /booking/appointments": { body: [] },
      "GET /booking/preview": { body: { calendar: "ok", slots: [slot, slot2] } },
      "GET /prices": { body: prices },
      "POST /booking/appointments": { status: 201, body: { id: "new1", told: true } },
    });
    renderAt("/appointments?day=2026-11-06");
    // the day says its free times; one click opens «حجز جديد» at that time
    const free = await screen.findByRole("region", { name: "الأوقات المتاحة" });
    fireEvent.click(await within(free).findByRole("button", { name: /احجز الساعة 5:00/ }));
    const dialog = await screen.findByRole("dialog", { name: /حجز جديد/ });
    expect(within(dialog).getByRole("radio", { name: /5:00/ }).getAttribute("aria-checked")).toBe("true");
    expect(await within(dialog).findByText(/المبلغ 600 جنيه/)).toBeTruthy();
    // B-05 «مفيش كاش»: paid in advance by transfer only, nothing «on arrival»
    expect(within(dialog).queryByRole("radio", { name: /نقدًا/ })).toBeNull();
    expect(within(dialog).queryByRole("radio", { name: "سيدفع عند الحضور" })).toBeNull();

    fireEvent.change(within(dialog).getByLabelText(/رقم الهاتف/), { target: { value: "01000000091" } });
    fireEvent.change(within(dialog).getByLabelText("اسم العميل"), { target: { value: "محمد أحمد" } });
    fireEvent.change(within(dialog).getByLabelText("طريقة الاتصال"), { target: { value: "facetime" } });
    fireEvent.click(within(dialog).getByRole("radio", { name: "حوّل عبر InstaPay" }));
    fireEvent.click(within(dialog).getByRole("button", { name: "تأكيد الحجز" }));

    await vi.waitFor(() => expect(calls.find((c) => c.method === "POST" && c.path === "/booking/appointments")?.body).toEqual({
      phone: "01000000091", name: "محمد أحمد", service: "consultation_phone_video", start: slot, call_app: "facetime", matter: null,
      paid: "instapay", tell: true,
    }));
    expect(await screen.findByText("تم الحجز ✅، وسيصل تأكيد الحجز إلى العميل على واتساب")).toBeTruthy();
    await vi.waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("a meeting by the wallet; a time just taken says so and asks the free times again; outside WhatsApp's 24 hours it says to phone him", async () => {
    vi.useFakeTimers({ toFake: ["Date"] });
    vi.setSystemTime(new Date("2026-11-05T10:00:00Z"));
    const calls = serve({
      "GET /auth/me": { body: staff },
      "GET /booking/month": { body: month },
      "GET /booking/appointments": { body: [] },
      "GET /booking/preview": { body: { calendar: "ok", slots: [slot, slot2] } },
      "GET /prices": { body: prices },
      "POST /booking/appointments": [{ status: 409, body: { error: "taken" } }, { status: 201, body: { id: "new2", told: false } }],
    });
    renderAt("/appointments?day=2026-11-06");
    fireEvent.click(await screen.findByRole("button", { name: "حجز جديد" }));
    const dialog = await screen.findByRole("dialog", { name: /حجز جديد/ });
    fireEvent.click(within(dialog).getByRole("radio", { name: "مقابلة في المكتب" }));
    expect(within(dialog).queryByLabelText("طريقة الاتصال")).toBeNull(); // a meeting: nobody calls
    fireEvent.change(within(dialog).getByLabelText(/رقم الهاتف/), { target: { value: "01000000091" } });
    fireEvent.click(await within(dialog).findByRole("radio", { name: /5:00/ }));
    fireEvent.click(within(dialog).getByRole("radio", { name: "حوّل عبر المحفظة" }));
    const previews = () => calls.filter((c) => c.path === "/booking/preview").length;
    const before = previews();
    fireEvent.click(within(dialog).getByRole("button", { name: "تأكيد الحجز" }));
    expect(await within(dialog).findByText("حُجز هذا الوقت للتو. اختر وقتًا آخر.")).toBeTruthy();
    await vi.waitFor(() => expect(previews()).toBeGreaterThan(before)); // the free times asked again
    expect((within(dialog).getByRole("button", { name: "تأكيد الحجز" }) as HTMLButtonElement).disabled).toBe(true); // the time unpicked

    fireEvent.click(within(dialog).getByRole("radio", { name: /5:30/ }));
    fireEvent.click(within(dialog).getByRole("button", { name: "تأكيد الحجز" }));
    await vi.waitFor(() => expect(calls.filter((c) => c.method === "POST" && c.path === "/booking/appointments").at(-1)?.body)
      .toMatchObject({ service: "consultation_office", start: slot2, call_app: null, paid: "wallet", tell: true }));
    expect(await screen.findByText(/لم يُرسل التأكيد على واتساب لأن العميل لم يراسل المكتب خلال آخر 24 ساعة/)).toBeTruthy();
  });

  it("a booking made by the office says so on its card, with who booked it and how the transfer came", async () => {
    const today = new Intl.DateTimeFormat("en-CA", { timeZone: "Africa/Cairo" }).format(new Date());
    const later = new Date(Date.now() + 2 * 3_600_000).toISOString();
    serve({
      "GET /auth/me": { body: staff },
      "GET /booking/month": { body: [day(today)] },
      "GET /booking/appointments": { body: [{ ...appointment, service: "consultation_office", start: later, end: later, payment: "verified",
        call_app: null, booked_by: "ياسمين", paid_via: "instapay" }] },
    });
    renderAt("/appointments");
    const card = (await within(await screen.findByRole("region", { name: "حجوزات اليوم" })).findByText(/محمد أحمد علي حسن/)).closest("li")!;
    expect(within(card).getByText("حجز من المكتب")).toBeTruthy();
    expect(within(card).getByText(/حجزه: ياسمين/)).toBeTruthy();
    expect(within(card).getByText(/\(InstaPay\)/)).toBeTruthy();
    expect(within(card).queryByRole("button", { name: /تسجيل الدفع/ })).toBeNull();
  });

});
