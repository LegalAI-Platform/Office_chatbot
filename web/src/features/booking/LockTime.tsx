import { useState } from "react";
import { createPortal } from "react-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ApiError, errorMessage } from "../../shared/api/client";
import { can, useMe } from "../../shared/api/session";
import { toast } from "../../shared/ui/feedback";
import { Icon } from "../../shared/ui/Icon";
import { Button, Field } from "../../shared/ui/ui";
import { booking, cairoDate, hhmm, type Appointment, type Done } from "./api";
import { Confirm, Dialog, longDay, Segmented, TimeSelect } from "./parts";

// v1.118 (B-24): «🔒 إغلاق وقت» on the home page. The owner, for the lawyer: close a time from the phone at any hour of any
// day, without going through «المواعيد». A day (today, tomorrow or another), the whole day or from … to …, an optional
// reason, and the same question as «المواعيد» when a booking falls in that time (B-22: each client is offered another time
// or a full refund). The closed times ahead are inside the window, each with «فتح مرة أخرى». The app puts the button on the
// home page (features stay apart), and it shows itself to everyone with schedule.manage only; the rules stay the booking's
// own (POST/DELETE /booking/exceptions).

type When = "today" | "tomorrow" | "other";
type Span = "day" | "hours";
type Lock = { day: string; kind: "closed_day" | "closed_hours"; start?: number; end?: number; reason: string };

const WHEN: { value: When; label: string; icon: "sun" | "forward" | "calendar" }[] = [
  { value: "today", label: "اليوم", icon: "sun" },
  { value: "tomorrow", label: "غدًا", icon: "forward" },
  { value: "other", label: "يوم آخر", icon: "calendar" },
];
const SPAN: { value: Span; label: string; icon: "lock" | "clock" }[] = [
  { value: "day", label: "اليوم بالكامل", icon: "lock" },
  { value: "hours", label: "من … إلى …", icon: "clock" },
];

/** «yyyy-mm-dd» and n days, by the calendar (24 hours would land on the same date the night Cairo's clocks go back). */
export const addDays = (day: string, n: number): string => {
  const d = new Date(`${day}T12:00:00Z`);
  d.setUTCDate(d.getUTCDate() + n);
  return d.toISOString().slice(0, 10);
};

const clock = new Intl.DateTimeFormat("en-GB", { timeZone: "Africa/Cairo", hour: "2-digit", minute: "2-digit", hourCycle: "h23" });

/** The next quarter of an hour in Cairo (23:45 at the latest): where «من» starts, so today's list does not open in the morning. */
export const nextQuarter = (now: Date): number => {
  const [h = 0, m = 0] = clock.format(now).split(":").map(Number);
  return Math.min(Math.ceil((h * 60 + m) / 15) * 15, 1425);
};

/**
 * The button under the home page's greeting. The window opens over the whole page (a portal to the body): the banner is a
 * layer of its own, and the cards that float over it would cover a window opened inside it.
 */
export function LockTime() {
  const { data: me } = useMe();
  const [open, setOpen] = useState(false);
  if (!can(me, "schedule.manage")) return null;
  return (
    <>
      <Button variant="primary" className="!min-h-10 w-fit !px-4 text-[14px] shadow-[0_8px_18px_-8px_rgb(140_98_58/0.8)]" onClick={() => setOpen(true)}>
        <Icon name="lock" className="size-4" />
        إغلاق وقت
      </Button>
      {open ? createPortal(<LockDialog onClose={() => setOpen(false)} />, document.body) : null}
    </>
  );
}

function LockDialog({ onClose }: { onClose: () => void }) {
  const qc = useQueryClient();
  const [now] = useState(() => new Date());
  const today = cairoDate(now);
  const tomorrow = addDays(today, 1);
  const [when, setWhen] = useState<When>("today");
  const [other, setOther] = useState(() => addDays(today, 2));
  const [span, setSpan] = useState<Span>("day");
  const [from, setFrom] = useState(() => nextQuarter(now));
  const [to, setTo] = useState(() => Math.min(nextQuarter(now) + 60, 1440));
  const [reason, setReason] = useState("");
  // A time with bookings in it: the list, and the same request again with confirm (as «تعديل هذا اليوم»).
  const [ask, setAsk] = useState<{ list: Appointment[]; again: () => void } | null>(null);
  const [reopened, setReopened] = useState(false);
  const day = when === "today" ? today : when === "tomorrow" ? tomorrow : other;
  const closed = useQuery({ queryKey: ["booking", "closed"], queryFn: booking.closed });
  const refresh = () => void qc.invalidateQueries({ queryKey: ["booking"] });
  const asked = (e: Error, again: () => void) => {
    if (e instanceof ApiError && e.code === "has_bookings") setAsk({ list: e.data?.appointments as Appointment[], again });
  };
  const told = (r: Done) => (r.cancelled > 0 ? ` عدد الحجوزات الملغاة: ${r.cancelled}، وسيُبلغ حازم العملاء.` : "");
  // «متابعة وإبلاغ العملاء» sends the very request whose bookings were listed; changing the day or the time asks again
  const lock = useMutation({
    mutationFn: ({ body, confirm }: { body: Lock; confirm: boolean }) => booking.addException({ ...body, confirm }),
    onSuccess: (r) => { setAsk(null); refresh(); toast(`تم إغلاق الوقت ✅${told(r)}`); onClose(); },
    onError: (e, v) => asked(e, () => lock.mutate({ body: v.body, confirm: true })),
  });
  const reopen = useMutation({
    mutationFn: ({ id, confirm }: { id: string; confirm: boolean }) => booking.removeException(id, confirm),
    onSuccess: () => { setAsk(null); setReopened(true); refresh(); },
    onError: (e, v) => asked(e, () => reopen.mutate({ id: v.id, confirm: true })),
  });
  const edit = <T,>(set: (v: T) => void) => (v: T) => { set(v); setAsk(null); lock.reset(); };
  const pick = (m: number) => { setFrom(m); if (to <= m) setTo(Math.min(m + 60, 1440)); };
  const send = () => {
    setReopened(false);
    lock.mutate({ body: span === "day" ? { day, kind: "closed_day", reason } : { day, kind: "closed_hours", start: from, end: to, reason }, confirm: false });
  };
  const dayWord = (d: string) => (d === today ? "اليوم · " : d === tomorrow ? "غدًا · " : "") + longDay(d);
  const busy = lock.isPending || reopen.isPending;

  return (
    <Dialog title={<><Icon name="lock" className="size-5 text-gold-ink" />إغلاق وقت</>} onClose={onClose} closeLabel="إغلاق النافذة">
      <div className="grid gap-2">
        <Segmented label="اليوم المطلوب" value={when} options={WHEN} onChange={edit(setWhen)} />
        {when === "other" ? (
          <Field label="التاريخ" type="date" min={today} value={other} required onChange={(e) => edit(setOther)(e.target.value)} />
        ) : null}
        <p className="text-[13px] font-semibold text-ink-soft">{day ? dayWord(day) : "اختر التاريخ."}</p>
      </div>

      <div className="grid gap-2">
        <Segmented label="الوقت المطلوب" value={span} options={SPAN} onChange={edit(setSpan)} />
        {span === "hours" ? (
          <div className="flex flex-wrap items-center gap-2 rounded-[14px] bg-card/50 px-3 py-2 text-sm font-semibold">
            من <TimeSelect value={from} onChange={edit(pick)} label="من" max={1425} /> إلى <TimeSelect value={to} onChange={edit(setTo)} label="إلى" min={from + 15} />
          </div>
        ) : null}
      </div>

      <Field label="السبب (اختياري)" value={reason} maxLength={200} placeholder="مثلًا: لدى المستشار جلسة" onChange={(e) => edit(setReason)(e.target.value)} />
      <Button variant="primary" className="w-fit" busy={lock.isPending && !ask} disabled={!day} onClick={send}>
        <Icon name="lock" className="size-4" />
        إغلاق
      </Button>

      {ask ? (
        <Confirm list={ask.list} busy={busy} onYes={ask.again} onNo={() => { setAsk(null); lock.reset(); reopen.reset(); }} />
      ) : lock.isError || reopen.isError ? <p className="text-sm text-bad" role="alert">{errorMessage(lock.error ?? reopen.error)}</p> : null}

      <section className="grid gap-1.5 border-t border-line/60 pt-3" aria-label="الأوقات المغلقة القادمة">
        <h3 className="text-[12.5px] font-bold text-ink-soft">الأوقات المغلقة القادمة</h3>
        {reopened ? <p className="text-sm font-semibold text-green-ink" role="status">تم فتح الوقت مرة أخرى ✅</p> : null}
        {closed.isPending ? <p className="text-sm text-ink-soft">جارٍ التحميل…</p>
          : closed.isError ? <p className="text-sm text-bad" role="alert">{errorMessage(closed.error)}</p>
            : closed.data.length === 0 ? <p className="text-sm text-ink-soft">لا توجد أوقات مغلقة.</p> : (
              <ul className="grid gap-1.5">
                {closed.data.map((e) => (
                  <li key={e.id} className="flex flex-wrap items-center gap-2 rounded-[14px] border border-line/60 bg-card/60 py-1.5 ps-3 pe-1.5 text-sm">
                    <span aria-hidden className="size-2 shrink-0 rounded-full bg-red" />
                    <span className="min-w-0 flex-1">
                      <b>{dayWord(e.day)} · {e.kind === "closed_day" ? "اليوم بالكامل" : <span className="tabular">{hhmm(e.start!)}–{hhmm(e.end!)}</span>}</b>
                      <span className="text-ink-soft">{e.reason ? ` · ${e.reason}` : ""}{e.by ? ` · ${e.by}` : ""}</span>
                    </span>
                    <Button variant="ghost" className="!min-h-9 !px-3" busy={reopen.isPending && reopen.variables?.id === e.id} disabled={busy}
                      onClick={() => { setReopened(false); reopen.mutate({ id: e.id, confirm: false }); }}>
                      <Icon name="refresh" className="size-4" />
                      فتح مرة أخرى
                    </Button>
                  </li>
                ))}
              </ul>
            )}
      </section>
    </Dialog>
  );
}
