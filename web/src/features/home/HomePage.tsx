import { useId, useState, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import { Link } from "react-router";
import { api, errorMessage } from "../../shared/api/client";
import { openChatwoot } from "../../shared/api/chatwoot";
import { useDashboard } from "../../shared/api/dashboard";
import { can, useMe } from "../../shared/api/session";
import type { DashboardTask, MonthReport } from "../../shared/api/types";
import { BOOKING_SERVICES, label, URGENT_TYPES as URGENT } from "../../shared/lib/labels";
import { CONVERSATIONS, countWords, firstAndMore, groupByClient, shortType, thingsWords } from "../../shared/lib/group";
import { cairoDate, cairoDayWord, cairoHour, cairoMonth, cairoWeek, timeAgo } from "../../shared/lib/time";
import { Icon, type IconName } from "../../shared/ui/Icon";
import { OwnerImg, type OwnerImage } from "../../shared/ui/Owner";
import { ErrorState } from "../../shared/ui/ui";

/** The fields of /booking/appointments this page shows (the booking feature has the whole type; features stay apart). */
interface Appointment {
  id: string; service: string; start: string; state: string; name: string | null; payment: string | null;
  call_app: "whatsapp" | "facetime" | "meet" | "phone" | null;
}
const who = (t: DashboardTask) => t.client_name ?? "رقم بلا اسم";
// every card of the page asks again each minute, like the tasks and the bell, so a booking made on WhatsApp shows up
// on a screen left open. v1.106: and at once when the bell's stream says the office's data changed (shared/api/alerts);
// the minute stays as the fallback
const LIVE = 60_000;

/**
 * «الرئيسية» exactly as the owner's mockups lay it out. Tasks are real (TASK 07a); appointments and
 * the receipts waiting for a review come from the payments (TASK 09); today's and the next appointments are the booking's.
 */
export function HomePage({ actions }: {
  /**
   * v1.118: the banner's buttons under the greeting, given by the app (features stay apart): «🔒 إغلاق وقت» is the booking's
   * own, and shows itself only to whoever manages the schedule.
   */
  actions?: ReactNode;
} = {}) {
  const { data: me } = useMe();
  const dash = useDashboard();
  // TASK 09: the receipts waiting for a person's review (the system never confirms a payment).
  const receipts = useQuery({ queryKey: ["payments", "review"], queryFn: () => api<unknown[]>("GET", "/payments?show=review"), refetchInterval: LIVE });
  const now = new Date();
  // TASK 12: today's appointments (held or confirmed) are a real number now.
  const today = cairoDate(now);
  const appointments = useQuery({
    queryKey: ["booking", "appointments", "today", today],
    queryFn: () => api<Appointment[]>("GET", `/booking/appointments?from=${today}&to=${today}`),
    refetchInterval: LIVE,
  });
  const todayList = appointments.data?.filter(isOpen).sort(byStart);
  const todays = todayList?.length;
  // the next two weeks (after today), for «أقرب المواعيد القادمة»
  const from = cairoDate(new Date(now.getTime() + 86_400_000));
  const to = cairoDate(new Date(now.getTime() + 14 * 86_400_000));
  const next = useQuery({
    queryKey: ["booking", "appointments", "next", from, to],
    queryFn: () => api<Appointment[]>("GET", `/booking/appointments?from=${from}&to=${to}`),
    refetchInterval: LIVE,
  });
  const nextList = next.data?.filter(isOpen).sort(byStart);
  // «الشهر ده» for whoever sees the reports
  const month = can(me, "reports.view");
  const greeting = cairoHour(now) < 12 ? "صباح الخير" : "مساء الخير";
  // the owner: the name follows the account that is signed in (it was «أستاذ سعد» for every lawyer); a lawyer keeps «أستاذ»
  // before his first name, unless the name already carries a title
  const first = (me?.display_name ?? "").replace(/^(الأستاذ|الاستاذ|أستاذ|استاذ|المستشار|الدكتور|دكتور)\s+/, "").split(/\s+/)[0] ?? "";
  const name = me?.role === "lawyer" && first ? `أستاذ ${first}` : first;

  return (
    // from a laptop's width the page fills the screen to its foot (the owner: the space under the cards looked empty):
    // the screen less the top bar (4.9rem) and the main area's foot padding (2rem)
    <div className="-mx-4 -mt-4 flex flex-col gap-5 pb-2 lg:-mx-7 lg:-mt-5 xl:min-h-[calc(100dvh-6.9rem)]">
      {/* the banner: the library, the scales and the lamp, fading into the page under the greeting */}
      <section className="relative isolate overflow-hidden">
        <OwnerImg name="hero" className="fade-right absolute inset-y-0 left-0 -z-10 h-full w-auto max-w-[75%] object-cover object-left" />
        <span className="absolute inset-0 -z-10 bg-gradient-to-l from-page via-page/60 to-transparent sm:hidden" aria-hidden />
        <div className="grid min-h-[13rem] content-center gap-1 px-4 pt-4 pb-20 lg:px-7">
          <h1 className="text-[26px] leading-tight font-bold text-hello lg:text-[34px]">{greeting} يا {name}</h1>
          <p className="text-[15px] lg:text-[18px]">إليك أهم ما تحتاج إلى معرفته اليوم</p>
          {/* v1.118: «🔒 إغلاق وقت» (the owner, for the lawyer: close a time from the phone, at any hour, without going through
              «المواعيد»); the margin keeps it clear of the cards over the banner, and an empty row takes no room */}
          <div className="mt-2 mb-3 flex flex-wrap gap-2 empty:hidden">{actions}</div>
        </div>
      </section>

      {/* the owner: the cards float over the banner's picture (half on it, half on the page), as in the mockup */}
      <div className="relative z-10 -mt-[5.5rem] flex flex-1 flex-col gap-5 px-4 lg:px-7">
        {dash.isError ? <ErrorState message={errorMessage(dash.error)} onRetry={() => void dash.refetch()} /> : null}

        {/* the four numbers (a phone: two by two, like «المهام», so the day's cards are on the first screen too) */}
        <div data-tour="home-kpis" className="grid grid-cols-2 gap-3 sm:gap-4 xl:grid-cols-4">
          <Kpi tone="gold" icon="stat_calendar_blue" title="مواعيد اليوم" value={appointments.isError ? null : todays} to="/appointments" more="عرض المواعيد" />
          <Kpi tone="sand" icon="stat_card_green" title="إيصالات تحتاج إلى تأكيد" value={receipts.isError ? null : receipts.data?.length} to="/receipts" more="عرض الإيصالات" />
          <Kpi tone="copper" icon="stat_alert_yellow" title="أمور عاجلة" value={dash.data?.urgent} series={dash.data?.urgent_by_day} to="/tasks?state=urgent" more="عرض التفاصيل" />
          <Kpi tone="mahogany" icon="stat_clock_red" title="مهام متأخرة" value={dash.data?.overdue} series={dash.data?.overdue_by_day} to="/tasks?state=overdue" more="عرض المهام" />
        </div>

        {/* the mockup's three columns: the calendar on the right, today's and the next appointments in the middle, the
            alerts and the tasks on the left, from a laptop's width (1280 px, a 1920 screen at 150% too). A tablet: the
            calendar beside today, the rest under it; a phone: one column. The three columns end on one line: the calendar
            and the left column set the height, and «أقرب المواعيد» scrolls inside what is left (the owner's choice); from
            a laptop's width the row also grows to the screen's foot. */}
        <div className="relative isolate grid flex-1 gap-4 md:grid-cols-[17rem_minmax(0,1fr)] xl:grid-cols-[17.5rem_minmax(0,1.5fr)_minmax(0,1fr)] 2xl:grid-cols-[19rem_minmax(0,1.45fr)_minmax(0,1fr)] 2xl:gap-5">
          {/* the soft light the glass shows through */}
          <div aria-hidden className="pointer-events-none absolute inset-0 -z-10 overflow-hidden">
            <span className="absolute -top-10 end-[2%] size-[22rem] rounded-full bg-gold/25 blur-[100px]" />
            <span className="absolute top-1/3 start-[30%] size-[20rem] rounded-full bg-blue/10 blur-[100px]" />
            <span className="absolute -bottom-10 start-[2%] size-[18rem] rounded-full bg-[#d9b48a]/30 blur-[100px]" />
          </div>
          <CalendarPanel now={now} items={todayList} />
          {/* the owner: nothing scrolls inside a card (a thick grey bar in the middle of the page was confusing): every card
              takes the height its content needs, and the page itself is the only thing that scrolls */}
          <div className="grid min-w-0 content-start gap-4 2xl:gap-5">
            <TodayPanel items={todayList} pending={appointments.isPending} failed={appointments.isError} />
            <UpcomingPanel now={now} items={nextList} pending={next.isPending} failed={next.isError} />
            {month ? <MonthPanel now={now} /> : null}
          </div>
          {/* fix/alert-flood: one card for what needs someone (it was «التنبيهات الأخيرة» and «المهام العاجلة والمتأخرة»,
              the same tasks twice) */}
          <div className="grid min-w-0 content-start gap-4 md:col-span-2 xl:col-span-1 2xl:gap-5">
            <NeedsYouPanel recent={dash.data?.recent} priority={dash.data?.priority} pending={dash.isPending} now={now} />
          </div>
        </div>
      </div>
    </div>
  );
}

// ---------- the four numbers ----------

type KpiTone = "gold" | "sand" | "copper" | "mahogany";

// The cards are «liquid glass» (the owner) in the office's own colours (the owner: «ألوان الكروت لها علاقة بلون هوية المكتب»): the
// brand's gold and bronze, a champagne sand, a copper and a deep mahogany for what is late, all warm like the library's picture.
// --kpi-tint is the glass's colour (styles.css, .kpi-glass); the numbers keep a strong ink of the same family in both themes.
const KPI: Record<KpiTone, { card: string; ink: string; stroke: string }> = {
  gold: { card: "kpi-glass [--kpi-tint:#e0a92e]", ink: "text-[#7a4f00]", stroke: "#b8860b" },
  sand: { card: "kpi-glass [--kpi-tint:#9a6a3a]", ink: "text-[#5a3718]", stroke: "#7a5028" },
  copper: { card: "kpi-glass [--kpi-tint:#e8742a]", ink: "text-[#9a3f00]", stroke: "#cf5f12" },
  mahogany: { card: "kpi-glass [--kpi-tint:#b02a3c]", ink: "text-[#8a1626]", stroke: "#a3202f" },
};

function Kpi({ tone, icon, title, value, series, to, more }: {
  tone: KpiTone; icon: OwnerImage; title: string; value: number | null | undefined; series?: number[] | undefined; to: string; more: string;
}) {
  const k = KPI[tone];
  // a phone (half the width): the same card, smaller; the week's line waits for a wider screen
  return (
    <section className={`relative isolate grid min-h-[8.5rem] grid-cols-[1fr_auto] overflow-hidden rounded-[24px] px-5 pt-4 pb-3 text-kpi-ink transition duration-300 hover:-translate-y-1 motion-reduce:transition-none motion-reduce:hover:translate-y-0 max-sm:min-h-0 max-sm:gap-x-2 max-sm:rounded-[20px] max-sm:px-3.5 max-sm:pt-3 max-sm:pb-2.5 ${k.card}`}>
      <div className="grid content-start">
        {/* a phone: room for two lines, so the numbers of two cards side by side stand level */}
        <h2 className="text-[18px] leading-snug font-bold max-sm:min-h-[2.75em] max-sm:text-[14px]">{title}</h2>
        <p className={`tabular text-[38px] leading-tight font-bold max-sm:text-[30px] ${k.ink}`}>
          {value === null ? "—" : value === undefined ? <span className="inline-block h-9 w-7 animate-pulse rounded bg-white/70" /> : value}
        </p>
      </div>
      <span className="grid size-16 place-items-center rounded-full border border-white/70 bg-white/45 shadow-[inset_0_1px_0_rgb(255_255_255/0.9),0_6px_16px_-8px_rgb(0_0_0/0.25)] backdrop-blur-sm max-sm:size-10">
        <OwnerImg name={icon} className="size-12 object-contain [filter:sepia(0.85)_saturate(1.5)_hue-rotate(-12deg)] max-sm:size-7" />
      </span>
      <div className="col-span-2 flex items-end justify-between gap-2">
        <Link to={to} className={`relative flex shrink-0 items-center gap-1.5 whitespace-nowrap text-[14px] font-bold after:absolute after:-inset-x-2 after:-inset-y-2.5 after:content-[''] max-sm:gap-1 max-sm:text-[12.5px] ${k.ink} hover:underline`}>
          {more}
          <Icon name="back" className="size-[18px] max-sm:size-4" />
        </Link>
        <Sparkline values={series} stroke={k.stroke} className="max-sm:hidden" />
      </div>
    </section>
  );
}

/** The last 7 days as a soft hill, oldest on the right (RTL). A faint dashed line when there is no data yet. */
function Sparkline({ values, stroke, className = "" }: { values?: number[] | undefined; stroke: string; className?: string }) {
  const id = useId().replace(/:/g, "");
  const w = 130, h = 40, pad = 4;
  if (!values || values.length < 2) {
    return (
      <svg viewBox={`0 0 ${w} ${h}`} className={`h-10 w-20 min-w-0 2xl:w-32 ${className}`} aria-hidden>
        <path d={`M4 ${h - 8} H${w - 4}`} stroke={stroke} strokeOpacity="0.35" strokeDasharray="3 4" strokeWidth="1.6" fill="none" />
      </svg>
    );
  }
  const max = Math.max(1, ...values);
  const pts = values.map((v, i) => [w - pad - (i * (w - 2 * pad)) / (values.length - 1), h - pad - (v / max) * (h - 2 * pad - 6)] as const);
  let d = `M${pts[0]![0]} ${pts[0]![1]}`;
  for (let i = 1; i < pts.length; i++) {
    const [x0, y0] = pts[i - 1]!;
    const [x1, y1] = pts[i]!;
    const mx = (x0 + x1) / 2;
    d += ` C${mx} ${y0} ${mx} ${y1} ${x1} ${y1}`;
  }
  const area = `${d} L${pts.at(-1)![0]} ${h} L${pts[0]![0]} ${h} Z`;
  return (
    <svg viewBox={`0 0 ${w} ${h}`} className={`h-10 w-20 min-w-0 2xl:w-32 ${className}`} role="img" aria-label={`آخر 7 أيام: ${[...values].join("، ")}`}>
      <defs>
        <linearGradient id={`f${id}`} x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor={stroke} stopOpacity="0.25" />
          <stop offset="1" stopColor={stroke} stopOpacity="0" />
        </linearGradient>
      </defs>
      <path d={area} fill={`url(#f${id})`} />
      <path d={d} stroke={stroke} strokeWidth="1.6" fill="none" strokeLinecap="round" />
    </svg>
  );
}

// ---------- the mockup's panel ----------

/**
 * Every card of the page as «liquid glass» (the owner: modern, clearly worked on): see-through over the page's soft
 * light, a warm glow inside, a lit top edge, and its icon in a small gold tile beside the title (and the count, if any).
 */
/** `tour`: what the tour's bubble points at (app/tourSteps.ts). */
function Panel({ title, icon, count, action, children, className = "", flush = false, tour }: {
  title: string; icon: IconName; count?: number | undefined; action?: ReactNode; children: ReactNode; className?: string; flush?: boolean;
  tour?: string;
}) {
  const id = useId();
  return (
    <section aria-labelledby={id} data-tour={tour} className={`liquid relative isolate flex min-w-0 flex-col overflow-hidden rounded-[18px] ${className}`}>
      <span aria-hidden className="pointer-events-none absolute -top-16 -end-10 -z-10 size-48 rounded-full bg-gold/20 blur-3xl" />
      <span aria-hidden className="pointer-events-none absolute inset-x-6 top-0 h-px bg-gradient-to-l from-transparent via-gold/70 to-transparent" />
      <header className="flex items-center justify-between gap-2 px-3.5 pt-3.5 pb-2.5">
        <span className="flex min-w-0 items-center gap-2">
          <span aria-hidden className="grid size-7 shrink-0 place-items-center rounded-xl bg-gradient-to-br from-gold-tint to-card text-gold-ink shadow-[inset_0_1px_0_rgb(255_255_255/0.5),0_2px_6px_-2px_rgb(60_44_20/0.2)]">
            <Icon name={icon} className="size-4" />
          </span>
          <h2 id={id} className="min-w-0 truncate text-[16px] font-bold 2xl:text-[19px]">{title}</h2>
          {count ? (
            <span className="tabular shrink-0 rounded-full border border-gold-line bg-gold-tint px-2 py-0.5 text-[11px] font-bold text-gold-ink">{count}</span>
          ) : null}
        </span>
        {action}
      </header>
      <div className={`flex min-h-0 flex-1 flex-col ${flush ? "" : "px-4 pb-4"}`}>{children}</div>
    </section>
  );
}

function SeeAll({ to }: { to: string }) {
  return (
    <Link to={to} className="shrink-0 whitespace-nowrap rounded-full border border-gold-line bg-card/60 px-2.5 py-1 text-[12px] font-semibold text-gold-ink shadow-[inset_0_1px_0_rgb(255_255_255/0.5)] backdrop-blur-sm transition hover:bg-gold-tint">
      عرض الكل
    </Link>
  );
}

// a row of a card's list: a small glass card of its own that lifts a little under the pointer
const ROW = "group relative flex items-center gap-2.5 overflow-hidden rounded-[14px] border border-line/60 bg-card/55 shadow-[inset_0_1px_0_rgb(255_255_255/0.45),0_4px_14px_-8px_rgb(60_44_20/0.25)] transition hover:-translate-y-px hover:border-gold-line hover:bg-card/80 hover:shadow-[0_10px_24px_-12px_rgb(60_44_20/0.35)] motion-reduce:transition-none motion-reduce:hover:translate-y-0";
const LIST = "grid min-h-0 grid-cols-[minmax(0,1fr)] content-start gap-2 px-3 pb-3";

const TH = "px-2 py-2 text-start text-[12px] font-semibold text-ink-soft";

// ---------- calendar ----------

// the week's short day names, so all seven fit a narrow column whole
const DAY_NAMES: Record<string, string> = {
  السبت: "سبت", الأحد: "أحد", الإثنين: "اثنين", الاثنين: "اثنين", الثلاثاء: "ثلاثاء", الأربعاء: "أربعاء", الخميس: "خميس", الجمعة: "جمعة",
};
// a dot per kind of appointment in the day's list (the mockup's colors)
const DOT: Partial<Record<IconName, string>> = { phone: "bg-red", video: "bg-blue", office: "bg-orange" };
const ARROW = "grid size-8 place-items-center rounded-full border border-line/60 bg-card/55 text-gold-ink shadow-[inset_0_1px_0_rgb(255_255_255/0.45)] transition hover:border-gold-line hover:bg-gold-tint";

/**
 * A week with today marked (the arrows move it a week at a time, a day opens on «المواعيد»), then today's appointments
 * in order, and «عرض كل المواعيد».
 */
function CalendarPanel({ now, items }: { now: Date; items?: Appointment[] | undefined }) {
  const [shift, setShift] = useState(0);
  const shown = new Date(now.getTime() + shift * 7 * 86_400_000);
  const today = cairoDate(now);
  const week = cairoWeek(shown).map((d) => ({ ...d, today: d.key === today }));
  return (
    <Panel title="تقويم المواعيد" icon="calendar" action={<SeeAll to="/appointments" />} flush>
      <div className="flex items-center justify-between px-4 py-1.5">
        <button type="button" onClick={() => setShift((w) => w - 1)} aria-label="الأسبوع السابق" className={ARROW}>
          <Icon name="back" className="size-5" />
        </button>
        <button type="button" onClick={() => setShift(0)} disabled={shift === 0} aria-label="العودة إلى الأسبوع الحالي"
          className="rounded-full px-2 text-[16px] font-bold transition enabled:hover:bg-gold-tint enabled:hover:text-gold-ink">{cairoMonth(shown)}</button>
        <button type="button" onClick={() => setShift((w) => w + 1)} aria-label="الأسبوع التالي" className={ARROW}>
          <Icon name="forward" className="size-5" />
        </button>
      </div>
      <ol className="mx-3 mb-3 grid grid-cols-7 rounded-[16px] border border-line/60 bg-card/45 px-1 py-2 text-center shadow-[inset_0_1px_0_rgb(255_255_255/0.45)]" aria-label={shift === 0 ? "الأسبوع الحالي" : "أسبوع آخر"}>
        {week.map((d) => (
          <li key={d.key} className="min-w-0" aria-current={d.today ? "date" : undefined}>
            <Link to={`/appointments?day=${d.key}`} aria-label={`مواعيد ${d.weekday} ${d.day}`} className="grid justify-items-center gap-1.5 rounded-[12px] py-0.5 transition hover:bg-gold-tint/60">
            <span className={`max-w-full truncate text-[10.5px] ${d.today ? "font-bold text-gold-ink" : "text-ink-soft"}`}>{DAY_NAMES[d.weekday] ?? d.weekday}</span>
            <span className={`tabular grid size-8 place-items-center rounded-full text-[14px] font-semibold ${d.today ? "bg-gradient-to-b from-[#dcb98c] to-[#a87a48] text-[#2a2117] shadow-[inset_0_1px_0_rgb(255_255_255/0.6),0_0_0_4px_rgb(176_133_82/0.22),0_6px_14px_-4px_rgb(176_133_82/0.7)]" : ""}`}>{d.day}</span>
            </Link>
          </li>
        ))}
      </ol>
      <div className="flex flex-1 flex-col">
        {/* a phone (one column): «مواعيد اليوم» comes right under this card with the payments too, so the list is not
            said twice */}
        <h3 className="px-4 pb-2 text-[14px] font-bold max-md:hidden">مواعيد اليوم{items ? ` (${items.length})` : ""}</h3>
        {!items?.length ? (
          <p className="px-4 pt-1 pb-3 text-[13px] text-ink-soft max-md:hidden">{items ? "لا توجد مواعيد اليوم." : "…"}</p>
        ) : (
          <ul className={`${LIST} gap-1.5 pb-0 max-md:hidden`}>
            {items.map((a) => {
              const k = kindOf(a);
              return (
                <li key={a.id}>
                  <Link to="/appointments" className={`${ROW} gap-2 rounded-[12px] px-2.5 py-2 text-[12.5px]`}>
                    <span className={`size-2 shrink-0 rounded-full ${DOT[k.icon] ?? "bg-blue"}`} aria-hidden />
                    <span className="tabular shrink-0 font-semibold" dir="ltr">{clock(a.start)}</span>
                    <span className="min-w-0 flex-1 truncate">{k.text} - {client(a)}</span>
                    <Icon name="chevron-start" className="size-3.5 shrink-0 text-ink-soft transition group-hover:-translate-x-0.5 group-hover:text-gold-ink" />
                  </Link>
                </li>
              );
            })}
          </ul>
        )}
        {/* at the foot of the column, level with the other two */}
        <div className="mt-auto p-3">
          <Link to="/appointments" className="btn-gold flex min-h-10 items-center justify-center gap-2 rounded-full border text-[14px] font-semibold shadow-[inset_0_1px_0_rgb(255_255_255/0.4),0_8px_18px_-8px_rgb(140_98_58/0.8)] transition hover:brightness-105">
            <Icon name="calendar" className="size-4" />
            عرض كل المواعيد
          </Link>
        </div>
      </div>
    </Panel>
  );
}

// ---------- today's appointments ----------

const isOpen = (a: Appointment) => a.state === "confirmed" || a.state === "pending_payment";
const byStart = (a: Appointment, b: Appointment) => a.start.localeCompare(b.start);
const client = (a: Appointment) => a.name ?? "رقم بلا اسم";
// «09:00» as in the mockup (24 hours, Cairo), the same in both languages' directions
const clockFmt = new Intl.DateTimeFormat("en-GB", { timeZone: "Africa/Cairo", hour: "2-digit", minute: "2-digit", hourCycle: "h23" });
const clock = (iso: string) => clockFmt.format(new Date(iso));

/** The kind of appointment as the mockup draws it: the icon, then the words. */
function kindOf(a: Appointment): { icon: IconName; text: string } {
  if (a.service === "consultation_office" || a.service.startsWith("urf_")) return { icon: "office", text: label(BOOKING_SERVICES, a.service) };
  if (a.service === "consultation_urgent") return { icon: "phone", text: "استشارة عاجلة" };
  if (a.call_app === "meet" || a.call_app === "facetime") return { icon: "video", text: "استشارة بالفيديو" };
  if (a.call_app === "phone") return { icon: "phone", text: "مكالمة عادية" }; // v1.49
  return { icon: "phone", text: "استشارة هاتفية" };
}

/** The payment in the office's words (never «مدفوع» before a person checked the transfer). */
function paidOf(a: Appointment): { tone: string; text: string; paid: boolean } {
  switch (a.payment) {
    case "verified": return { tone: "green", text: "مدفوع", paid: true };
    case "proof_received": case "duplicate_suspected": return { tone: "blue", text: "في انتظار المراجعة", paid: false };
    case "partial": return { tone: "orange", text: "مدفوع جزئيًا", paid: false };
    case "not_received": return { tone: "red", text: "لم يتم الدفع", paid: false };
    case "refund_requested": case "refunded": return { tone: "grey", text: "استرداد", paid: false };
    default: return { tone: "orange", text: "في انتظار الدفع", paid: false };
  }
}

function TodayPanel({ items, pending, failed }: { items?: Appointment[] | undefined; pending: boolean; failed: boolean }) {
  const heads = ["الوقت", "العميل", "النوع", "حالة الدفع", "الإجراءات"];
  return (
    <Panel title="مواعيد اليوم" icon="clock" count={items?.length} action={<SeeAll to="/appointments" />} flush>
      {pending ? <Rows n={4} /> : failed ? (
        <Quiet icon="stat_calendar_blue" title="مواعيد اليوم غير متاحة الآن">حاول مرة أخرى بعد قليل.</Quiet>
      ) : !items?.length ? (
        <Quiet icon="stat_calendar_blue" title="لا توجد مواعيد اليوم">ستظهر هنا مواعيد اليوم وحالة الدفع الخاصة بها.</Quiet>
      ) : (
        <>
          {/* a phone: one row of two lines per appointment */}
          <ul className={`${LIST} sm:hidden`}>
            {items.map((a) => {
              const k = kindOf(a), p = paidOf(a);
              return (
                <li key={a.id} className={`${ROW} grid grid-cols-[auto_minmax(0,1fr)_auto] gap-x-3 gap-y-1 px-3 py-2.5 hover:translate-y-0`}>
                  <span className="tabular row-span-2 rounded-[10px] bg-gold-tint px-2 py-1 text-[14px] font-bold text-gold-ink" dir="ltr">{clock(a.start)}</span>
                  <span className="truncate font-bold">{client(a)}</span>
                  <Pill tone={p.tone}>{p.text}</Pill>
                  <span className="flex min-w-0 items-center gap-1.5 text-[13px] text-ink-soft"><Icon name={k.icon} className="size-4 shrink-0" /><span className="truncate">{k.text}</span></span>
                  <Actions a={a} paid={p.paid} />
                </li>
              );
            })}
          </ul>
          {/* wider: the mockup's table */}
          <div className="soft-scroll hidden overflow-x-auto px-3 pb-3 sm:block">
            <table className="w-full border-separate border-spacing-y-0.5 text-[12.5px] 2xl:text-[13.5px]">
              <thead>
                <tr>{heads.map((h) => <th key={h} className={`${TH} border-y border-line/60 bg-card/55 first:rounded-s-[12px] first:border-s last:rounded-e-[12px] last:border-e`}>{h}</th>)}</tr>
              </thead>
              <tbody>
                {items.map((a) => {
                  const k = kindOf(a), p = paidOf(a), t = TINT[k.icon] ?? TINT.phone!;
                  return (
                    <tr key={a.id} className="[&>td]:border-y [&>td]:border-transparent [&>td]:transition [&>td:first-child]:rounded-s-[12px] [&>td:last-child]:rounded-e-[12px] hover:[&>td]:border-gold-line/60 hover:[&>td]:bg-gold-tint/45">
                      <td className="whitespace-nowrap px-2 py-1" dir="ltr">
                        <span className="tabular inline-block rounded-full border border-line/70 bg-card/70 px-2 py-0.5 font-bold">{clock(a.start)}</span>
                      </td>
                      <td className="max-w-[7rem] truncate px-2 py-1 font-semibold 2xl:max-w-[10rem]">{client(a)}</td>
                      <td className="whitespace-nowrap px-2 py-1">
                        <span className="flex items-center gap-1.5">
                          <span className={`grid size-6 place-items-center rounded-lg bg-gradient-to-b ${t.tile} ${t.ink}`}><Icon name={k.icon} className="size-3.5" /></span>
                          {k.text}
                        </span>
                      </td>
                      <td className="px-2 py-1"><Pill tone={p.tone}>{p.text}</Pill></td>
                      <td className="px-2 py-1"><Actions a={a} paid={p.paid} /></td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </>
      )}
    </Panel>
  );
}

/**
 * «التفاصيل» for a paid one, «التواصل» (this client's conversation in Chatwoot) for one still waiting for the money;
 * ⋮ opens its day on «المواعيد».
 */
function Actions({ a, paid }: { a: Appointment; paid: boolean }) {
  const day = `/appointments?day=${cairoDate(new Date(a.start))}`;
  const button = "grid min-h-7 place-items-center whitespace-nowrap rounded-full border border-line/70 bg-card/70 px-3 text-[12px] font-semibold text-ink shadow-[inset_0_1px_0_rgb(255_255_255/0.5)] transition hover:border-gold-line hover:bg-gold-tint hover:text-gold-ink";
  return (
    <span className="flex items-center justify-end gap-1">
      {paid ? <Link to={day} className={button}>التفاصيل</Link>
        : <button type="button" onClick={() => void openChatwoot({ appointmentId: a.id })} className={button}>التواصل</button>}
      <Link to={day} aria-label="افتح يوم الموعد" className="grid size-7 place-items-center rounded-full text-ink-soft transition hover:bg-gold-tint hover:text-gold-ink">
        <Icon name="more" className="size-5" />
      </Link>
    </span>
  );
}

// ---------- urgent and late tasks ----------

// the thin line at a task's start, in its priority's color
const BAR: Record<string, string> = { orange: "bg-orange", red: "bg-red", blue: "bg-blue" };

function priority(t: DashboardTask): { tone: string; text: string } {
  if (URGENT.has(t.type)) return { tone: "orange", text: "عاجلة" };
  if (t.late) return { tone: "red", text: "متأخرة" };
  return { tone: "blue", text: "عادية" };
}

const RANK: Record<string, number> = { orange: 0, red: 1, blue: 2 };

/**
 * «محتاج منك» (fix/alert-flood, the tester: «both of these cards do the same, merge them»): every task that needs someone,
 * the most pressing first (urgent, then late, then by due time), one row per client that opens to show each. It replaced
 * «التنبيهات الأخيرة» and «المهام العاجلة والمتأخرة», which showed the same tasks twice.
 */
function NeedsYouPanel({ recent, priority: top, pending, now }: { recent?: DashboardTask[] | undefined; priority?: DashboardTask[] | undefined; pending: boolean; now: Date }) {
  // the active ones of both lists, once each (a finished task needs nobody)
  const seen = new Set<string>();
  const items = [...(top ?? []), ...(recent ?? [])]
    .filter((t) => t.state !== "done" && t.state !== "cancelled" && !seen.has(t.id) && seen.add(t.id))
    .sort((x, y) => (RANK[priority(x).tone] ?? 3) - (RANK[priority(y).tone] ?? 3) || x.due_at.localeCompare(y.due_at));
  const groups = groupByClient(items, (t) => t.client_name);
  return (
    // v1.110 (the owner: «عاوز جمل معبره بالعربيه الفصحي سيتيم مكتب محاماه»): not «مطلوب منك»
    <Panel title="بانتظار إجرائك" icon="tasks" count={groups.length} action={<SeeAll to="/tasks" />} flush>
      {pending ? <Rows n={4} /> : !items.length ? (
        <Quiet icon="alert_receipt_green" title="لا توجد مهام بانتظار إجرائك">ستظهر هنا المهام التي يفتحها حازم للمكتب.</Quiet>
      ) : (
        <ul className={LIST}>
          {groups.map((g) => (g.items.length === 1
            ? <li key={g.key}><PriorityRow t={g.items[0]!} now={now} /></li>
            : <PriorityGroup key={g.key} items={g.items} now={now} />))}
        </ul>
      )}
    </Panel>
  );
}

function PriorityRow({ t, now, inner = false }: { t: DashboardTask; now: Date; inner?: boolean }) {
  const p = priority(t);
  return (
    <Link to={`/tasks/${t.id}`} aria-label={`افتح مهمة ${who(t)}`} className={`${ROW} px-3 py-2.5 text-[13px] ${inner ? "!rounded-[10px] !shadow-none" : ""}`}>
      <span aria-hidden className={`absolute inset-y-2 start-0 w-[3px] rounded-full ${BAR[p.tone] ?? "bg-blue"}`} />
      <span className="grid size-[18px] shrink-0 place-items-center rounded-[6px] border border-ink-soft/40 bg-card/70 shadow-[inset_0_1px_0_rgb(255_255_255/0.6)] transition group-hover:border-gold" aria-hidden />
      <span className="grid min-w-0 flex-1 leading-snug">
        <span className="line-clamp-2 font-semibold">{shortType(t.type)}</span>
        <span className="line-clamp-2 text-[11.5px] text-ink-soft">{inner ? null : <><bdi>{who(t)}</bdi> · </>}<span className="whitespace-nowrap">{timeAgo(t.created_at, now)}</span></span>
      </span>
      <Pill tone={p.tone}>{p.text}</Pill>
      <span className="w-14 shrink-0 text-end text-[11.5px] text-ink-soft">{cairoDayWord(t.due_at, now)}</span>
    </Link>
  );
}

/** One client with several tasks: their name, how many, the most pressing state and the soonest due day; it opens to show each. */
function PriorityGroup({ items, now }: { items: DashboardTask[]; now: Date }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const first = items[0]!;
  // the most pressing of them speaks for the row: urgent, then late, then normal
  const top = items.map(priority).sort((a, b) => (RANK[a.tone] ?? 3) - (RANK[b.tone] ?? 3))[0]!;
  const soonest = items.map((t) => t.due_at).sort()[0]!;
  return (
    <li className={`${ROW} !block min-w-0`}>
      <button type="button" aria-expanded={open} aria-controls={id} onClick={() => setOpen(!open)}
        className="relative flex w-full items-center gap-2.5 px-3 py-2.5 text-start text-[13px]">
        <span aria-hidden className={`absolute inset-y-2 start-0 w-[3px] rounded-full ${BAR[top.tone] ?? "bg-blue"}`} />
        <span className="grid size-[18px] shrink-0 place-items-center rounded-[6px] bg-gold text-[10.5px] font-bold text-white tabular" aria-hidden>{items.length}</span>
        <span className="grid min-w-0 flex-1 leading-snug">
          <span className="line-clamp-2 font-semibold"><bdi>{who(first)}</bdi> <span className="whitespace-nowrap font-normal text-ink-soft">· {thingsWords(items.length)}</span></span>
          {open ? null : <span className="line-clamp-2 text-[11.5px] text-ink-soft">{firstAndMore(items.map((t) => t.type))}</span>}
        </span>
        <Pill tone={top.tone}>{top.text}</Pill>
        <span className="w-14 shrink-0 text-end text-[11.5px] text-ink-soft">{cairoDayWord(soonest, now)}</span>
        <Icon name="chevron-down" className={`size-4 shrink-0 text-ink-soft transition ${open ? "rotate-180" : ""}`} />
      </button>
      {open ? (
        <ul id={id} className="grid grid-cols-[minmax(0,1fr)] gap-1.5 border-t border-line/60 p-2 ps-5">
          {items.map((t) => <li key={t.id}><PriorityRow t={t} now={now} inner /></li>)}
        </ul>
      ) : null}
    </li>
  );
}

// ---------- the next appointments ----------

// the date tile of a row: the day's number over its name, in Cairo
const dayNum = new Intl.DateTimeFormat("en-US", { timeZone: "Africa/Cairo", day: "numeric" });
const dayName = new Intl.DateTimeFormat("ar-EG", { timeZone: "Africa/Cairo", weekday: "long" });
// each kind's own glass tint: the tile, its icon and the thin line at the row's start
const TINT: Partial<Record<IconName, { tile: string; ink: string; bar: string }>> = {
  phone: { tile: "from-gold/30 to-gold-tint", ink: "text-gold-ink", bar: "bg-gold" },
  video: { tile: "from-blue/25 to-blue-bg", ink: "text-blue-ink", bar: "bg-blue" },
  office: { tile: "from-orange/25 to-orange-bg", ink: "text-orange-ink", bar: "bg-orange" },
};

/**
 * The next six open appointments (two weeks ahead), nearest first: each one a small glass card with its date tile; the
 * list scrolls inside the row with a thin gold bar. Two free weeks: one short line.
 */
function UpcomingPanel({ now, items: open, pending, failed }: { now: Date; items?: Appointment[] | undefined; pending: boolean; failed: boolean }) {
  const items = open?.slice(0, 6);
  return (
    <Panel title="أقرب المواعيد القادمة" icon="calendar" count={open?.length} action={<SeeAll to="/appointments" />} className="min-h-0" flush>
      {pending ? <Rows n={4} /> : failed ? (
        <Quiet icon="top_calendar" title="المواعيد القادمة غير متاحة الآن">حاول مرة أخرى بعد قليل.</Quiet>
      ) : !items?.length ? (
        <p className="flex items-center gap-3 px-4 pb-4">
          <OwnerImg name="top_calendar" className="size-9 shrink-0 object-contain" />
          <span className="grid gap-0.5">
            <span className="text-[14px] font-bold">لا توجد مواعيد قادمة</span>
            <span className="text-[12.5px] text-ink-soft">لا توجد مواعيد في الأسبوعين القادمين حتى الآن.</span>
          </span>
        </p>
      ) : (
        <ul className={LIST} aria-label="أقرب المواعيد">
          {items.map((a) => {
            const k = kindOf(a);
            const t = TINT[k.icon] ?? TINT.phone!;
            const at = new Date(a.start);
            return (
              <li key={a.id}>
                <Link to={`/appointments?day=${cairoDate(at)}`}
                  className={`${ROW} gap-3 py-2 ps-2 pe-3`}>
                  <span aria-hidden className={`absolute inset-y-2 start-0 w-[3px] rounded-full ${t.bar}`} />
                  <span className={`grid w-12 shrink-0 place-items-center rounded-[11px] bg-gradient-to-b ${t.tile} py-1 leading-none shadow-[inset_0_1px_0_rgb(255_255_255/0.5)]`}>
                    <span className="tabular text-[17px] font-bold">{dayNum.format(at)}</span>
                    <span className="mt-0.5 max-w-full truncate px-0.5 text-[9.5px] text-ink-soft">{dayName.format(at)}</span>
                  </span>
                  <span className="grid min-w-0 flex-1 gap-0.5">
                    <span className="truncate text-[13.5px] font-bold 2xl:text-[14.5px]">{client(a)}</span>
                    <span className={`flex min-w-0 items-center gap-1.5 text-[12px] ${t.ink}`}>
                      <Icon name={k.icon} className="size-3.5 shrink-0" />
                      <span className="truncate">{k.text}</span>
                    </span>
                  </span>
                  <span className="grid shrink-0 justify-items-end gap-0.5">
                    <span className="tabular rounded-full border border-line/70 bg-card/70 px-2.5 py-0.5 text-[12.5px] font-bold" dir="ltr">{clock(a.start)}</span>
                    <span className="text-[11px] text-ink-soft">{cairoDayWord(a.start, now)}</span>
                  </span>
                  <Icon name="chevron-start" className="size-4 shrink-0 text-ink-soft transition group-hover:-translate-x-0.5 group-hover:text-gold-ink" />
                </Link>
              </li>
            );
          })}
        </ul>
      )}
    </Panel>
  );
}

// ---------- the month ----------

const MONTH_TILE: Record<string, string> = {
  gold: "from-gold/30 to-gold-tint text-gold-ink", green: "from-green/25 to-green-bg text-green-ink",
  blue: "from-blue/25 to-blue-bg text-blue-ink", orange: "from-orange/25 to-orange-bg text-orange-ink",
};
const egp = new Intl.NumberFormat("en-US");

/**
 * The AI's cost for the dashboard's tile, in dollars (v1.58: Anthropic's own price, what the account is charged; a pound
 * figure would need a daily exchange rate). The unit is in the tile's title like «وصل (جنيه)», so no «$» sign: two
 * decimals from a dollar up, three below it.
 */
const usdShort = (n: number) =>
  new Intl.NumberFormat("en-US", { minimumFractionDigits: n >= 1 ? 2 : 3, maximumFractionDigits: n >= 1 ? 2 : 3 }).format(n);

/** «الشهر ده» (the manager and the lawyer): the month's report in four numbers, as «التقارير» counts them. */
function MonthPanel({ now }: { now: Date }) {
  const month = cairoDate(now).slice(0, 7);
  const report = useQuery({ queryKey: ["report", month], queryFn: () => api<MonthReport>("GET", `/reports?month=${month}`), refetchInterval: LIVE });
  const r = report.data;
  const onTime = r && r.done ? Math.round((r.done_on_time / r.done) * 100) : null;
  const tiles: { icon: IconName; tone: string; title: string; value: string; sub?: string }[] = r ? [
    { icon: "user-plus", tone: "gold", title: "عملاء جدد", value: String(r.new_clients) },
    { icon: "check-circle", tone: "green", title: "مهام مكتملة", value: String(r.done), sub: `من ${r.tasks}` },
    { icon: "clock", tone: "blue", title: "في موعدها", value: onTime === null ? "—" : `${onTime}%` },
    { icon: "receipt", tone: "orange", title: "المستلم (جنيه)", value: egp.format(r.received) },
  ] : [];
  // v1.58: what the AI cost this month (the conversations are in «التقارير»): a line under the four, not a fifth tile left alone on
  // its own row (the tester)
  const ai = r?.ai_cost;
  return (
    <Panel title="هذا الشهر" icon="trend-up" action={<SeeAll to="/reports" />} className="min-h-0" flush tour="home-month">
      {report.isPending ? <Rows n={2} /> : report.isError ? (
        <Quiet icon="top_calendar" title="أرقام الشهر غير متاحة الآن">حاول مرة أخرى بعد قليل.</Quiet>
      ) : (
        // as many in a row as fit whole (a narrow column: two or three, then the rest under them), never a cut word
        <>
        <ul className="grid flex-1 grid-cols-2 gap-2 px-3 pb-3 2xl:grid-cols-4" aria-label="أرقام الشهر">
          {tiles.map((t) => (
            <li key={t.title} className={`${ROW} grid content-center gap-2 px-3 py-3 hover:translate-y-0`}>
              <span className="flex items-center gap-2">
                <span aria-hidden className={`grid size-8 shrink-0 place-items-center rounded-xl bg-gradient-to-br shadow-[inset_0_1px_0_rgb(255_255_255/0.5)] ${MONTH_TILE[t.tone]}`}>
                  <Icon name={t.icon} className="size-4" />
                </span>
                <span className="min-w-0 text-[12.5px] leading-snug font-semibold text-ink-soft">{t.title}</span>
              </span>
              <span className="flex items-baseline gap-1.5">
                <span className="tabular text-[24px] leading-none font-bold" dir="ltr">{t.value}</span>
                {t.sub ? <span className="text-[12px] text-ink-soft">{t.sub}</span> : null}
              </span>
            </li>
          ))}
        </ul>
        {ai ? (
          <p className="flex flex-wrap items-center gap-x-1.5 border-t border-line/60 px-4 py-2.5 text-[12.5px] text-ink-soft">
            <Icon name="trend-up" className="size-4 shrink-0 text-gold-ink" />
            تكلفة الذكاء الاصطناعي هذا الشهر:
            <span className="tabular font-bold text-ink" dir="ltr">{usdShort(ai.total_usd)}</span> دولار
            {ai.conversations > 0 ? <span>(في {countWords(ai.conversations, CONVERSATIONS)})</span> : null}
          </p>
        ) : null}
        </>
      )}
    </Panel>
  );
}

// ---------- small parts ----------

const PILL: Record<string, string> = {
  green: "text-green-ink bg-green-bg", blue: "text-blue-ink bg-blue-bg", orange: "text-orange-ink bg-orange-bg",
  red: "text-red-ink bg-red-bg", grey: "text-grey-ink bg-grey-bg",
};

/** The mockup's small status chip (the shared Chip is wider, for the tables of the other pages). */
function Pill({ tone, children }: { tone: string; children: ReactNode }) {
  return <span className={`inline-block whitespace-nowrap rounded-[6px] px-2 py-0.5 text-[11.5px] font-semibold ${PILL[tone] ?? PILL.grey}`}>{children}</span>;
}

function Quiet({ icon, title, children }: { icon: OwnerImage; title: string; children: string }) {
  return (
    <div className="grid flex-1 place-items-center px-4 pt-6 pb-8 text-center">
      <span className="grid justify-items-center gap-1.5">
        <OwnerImg name={icon} className="size-10 object-contain" />
        <span className="font-bold">{title}</span>
        <span className="text-[13px] text-ink-soft">{children}</span>
      </span>
    </div>
  );
}

function Rows({ n }: { n: number }) {
  return (
    <div className="grid gap-2 px-4 pb-4" role="status" aria-label="جارٍ التحميل">
      {Array.from({ length: n }, (_, i) => <div key={i} className="h-12 animate-pulse rounded-lg bg-card-2" />)}
    </div>
  );
}
