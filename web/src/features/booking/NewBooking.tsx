import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ApiError, errorMessage } from "../../shared/api/client";
import { priceMap, usePrices } from "../../shared/api/prices";
import { CALL_APPS, MATTER_TYPES } from "../../shared/lib/labels";
import { cairoTime } from "../../shared/lib/time";
import { Icon, type IconName } from "../../shared/ui/Icon";
import { toast } from "../../shared/ui/feedback";
import { Button, Field, Loading } from "../../shared/ui/ui";
import { booking, cairoDate, type NewBooking as Body, type PaidVia } from "./api";
import { Dialog, longDay, SELECT } from "./parts";

// 0078 (branch nehad): «حجز جديد» from the panel, for a client who called or came in. The free times are the ones Hazem
// would offer (the same rules and the lawyer's calendar). B-05 (DECISIONS v1.4: «مفيش كاش»): the client has paid in advance by
// InstaPay or the wallet and the person who books saw the transfer, like a receipt's review. The client gets the approved
// confirmation text on WhatsApp if asked and WhatsApp allows it (he wrote within the last 24 hours).

type Service = Body["service"];

const SERVICES: { value: Service; short: string; label: string; hint: string; icon: IconName; price: string }[] = [
  { value: "consultation_phone_video", short: "pv", label: "استشارة هاتفية أو بالفيديو", hint: "ربع ساعة، يتصل المستشار بالعميل", icon: "video", price: "price.phone_video" },
  { value: "consultation_office", short: "of", label: "مقابلة في المكتب", hint: "نصف ساعة، يحضر العميل إلى المكتب", icon: "office", price: "price.office" },
];
const PAID: { value: PaidVia; label: string; hint: string }[] = [
  { value: "instapay", label: "حوّل عبر InstaPay", hint: "رأيتَ التحويل وتأكدتَ من وصول المبلغ كاملًا." },
  { value: "wallet", label: "حوّل عبر المحفظة", hint: "رأيتَ التحويل وتأكدتَ من وصول المبلغ كاملًا." },
];
// the day's parts by the hour in Cairo
const cairoHour = (iso: string) => Number(new Intl.DateTimeFormat("en-US", { hour: "numeric", hourCycle: "h23", timeZone: "Africa/Cairo" }).format(new Date(iso)));
const PARTS: { label: string; has: (h: number) => boolean }[] = [
  { label: "الصباح", has: (h) => h < 12 },
  { label: "الظهر والعصر", has: (h) => h >= 12 && h < 17 },
  { label: "المساء", has: (h) => h >= 17 },
];

const ERRORS: Record<string, string> = {
  invalid_phone: "رقم الهاتف غير صحيح. اكتبه بالشكل 01012345678 أو +201012345678.",
  name_required: "هذا رقم جديد: اكتب اسم العميل.",
  not_free: "لم يعد هذا الوقت متاحًا. اختر وقتًا آخر.",
  taken: "حُجز هذا الوقت للتو. اختر وقتًا آخر.",
  already_booked: "لدى هذا العميل حجز قائم لنفس نوع الموعد.",
};

export function NewBookingDialog({ day: firstDay, start: firstStart, onClose, onBooked }: {
  day: string; start?: string; onClose: () => void; onBooked: (day: string) => void;
}) {
  const qc = useQueryClient();
  const today = cairoDate(new Date());
  const [phone, setPhone] = useState("");
  const [name, setName] = useState("");
  const [service, setService] = useState<Service>("consultation_phone_video");
  const [callApp, setCallApp] = useState<NonNullable<Body["call_app"]>>("whatsapp");
  const [matter, setMatter] = useState("");
  const [day, setDay] = useState(firstDay < today ? today : firstDay);
  const [start, setStart] = useState<string | undefined>(firstStart);
  const [paid, setPaid] = useState<PaidVia>("instapay");
  const [tell, setTell] = useState(true);
  const s = SERVICES.find((x) => x.value === service)!;
  const slots = useQuery({ queryKey: ["booking", "preview", day, s.short], queryFn: () => booking.preview(day, s.short) });
  const price = usePrices();
  const amount = price.data ? priceMap(price.data)[s.price] : undefined;
  // a time offered for one kind may not fit the other (a meeting is longer): only one of the day's free times stays picked
  const free = slots.data?.slots ?? [];
  const picked = start && free.includes(start) ? start : undefined;

  const add = useMutation({
    mutationFn: () => booking.add({
      phone: phone.trim(), name: name.trim(), service, start: picked!, call_app: service === "consultation_phone_video" ? callApp : null,
      matter: matter || null, paid, tell,
    }),
    onSuccess: (r) => {
      void qc.invalidateQueries({ queryKey: ["booking"] });
      toast(r.told ? "تم الحجز ✅، وسيصل تأكيد الحجز إلى العميل على واتساب"
        : tell ? "تم الحجز ✅. لم يُرسل التأكيد على واتساب لأن العميل لم يراسل المكتب خلال آخر 24 ساعة: أبلغه هاتفيًا." : "تم الحجز ✅");
      onBooked(day);
      onClose();
    },
    onError: (e) => {
      if (e instanceof ApiError && (e.code === "not_free" || e.code === "taken")) {
        setStart(undefined);
        void slots.refetch();
      }
    },
  });
  const error = add.error instanceof ApiError && add.error.code ? ERRORS[add.error.code] ?? errorMessage(add.error) : add.error ? errorMessage(add.error) : null;
  const ready = phone.trim().length >= 8 && !!picked;
  const step = "grid gap-2 rounded-[16px] border border-line/60 bg-card/45 p-3";
  const choice = "flex cursor-pointer items-start gap-3 rounded-[14px] border border-line/60 bg-card/60 px-3 py-2.5 text-sm transition has-checked:border-gold has-checked:bg-gold-tint focus-within:border-gold motion-reduce:transition-none";

  return (
    <Dialog title={<><Icon name="calendar" className="size-5 text-gold-ink" />حجز جديد</>} onClose={onClose}>
      <form className="grid gap-3" onSubmit={(e) => { e.preventDefault(); if (ready) add.mutate(); }}>
        <fieldset className={step}>
          <legend className="mb-1 px-1 text-[13px] font-bold text-ink-soft">العميل</legend>
          <Field label="رقم الهاتف" type="tel" dir="ltr" inputMode="tel" autoComplete="off" placeholder="01012345678" value={phone}
            onChange={(e) => setPhone(e.target.value)} required />
          <Field label="اسم العميل" value={name} maxLength={80} onChange={(e) => setName(e.target.value)}
            hint="مطلوب إذا كان الرقم جديدًا. لا يتغير اسم عميل مسجّل من قبل." />
        </fieldset>

        <fieldset className={step}>
          <legend className="mb-1 px-1 text-[13px] font-bold text-ink-soft">نوع الموعد</legend>
          <div className="grid gap-2 sm:grid-cols-2">
            {SERVICES.map((x) => (
              <label key={x.value} className={choice}>
                <input type="radio" name="service" className="sr-only" aria-label={x.label} checked={service === x.value}
                  onChange={() => setService(x.value)} />
                <Icon name={x.icon} className="mt-0.5 size-5 shrink-0 text-gold-ink" />
                <span className="grid gap-0.5"><span className="font-bold">{x.label}</span><span className="text-[12px] text-ink-soft">{x.hint}</span></span>
              </label>
            ))}
          </div>
          <div className="flex flex-wrap gap-3">
            {service === "consultation_phone_video" ? (
              <label className="grid gap-1 text-sm font-semibold">
                طريقة الاتصال
                <select className={SELECT} value={callApp} onChange={(e) => setCallApp(e.target.value as typeof callApp)}>
                  {(["whatsapp", "facetime", "meet", "phone"] as const).map((k) => <option key={k} value={k}>{CALL_APPS[k]}</option>)}
                </select>
              </label>
            ) : null}
            <label className="grid gap-1 text-sm font-semibold">
              نوع القضية (اختياري)
              <select className={SELECT} value={matter} onChange={(e) => setMatter(e.target.value)}>
                <option value="">غير محدد</option>
                {Object.entries(MATTER_TYPES).filter(([k]) => k !== "unclear" && k !== "urfi").map(([k, v]) => <option key={k} value={k}>{v}</option>)}
              </select>
            </label>
          </div>
        </fieldset>

        <fieldset className={step}>
          <legend className="mb-1 px-1 text-[13px] font-bold text-ink-soft">اليوم والوقت</legend>
          <Field label="اليوم" type="date" min={today} value={day} onChange={(e) => { setDay(e.target.value); setStart(undefined); }} />
          <p className="text-[12.5px] text-ink-soft">{longDay(day)}: الأوقات المتاحة كما يعرضها حازم (ساعات العمل وتقويم المستشار والحجوزات الأخرى).</p>
          {slots.isPending ? <Loading /> : free.length === 0 ? (
            <p className="rounded-[12px] bg-muted px-3 py-2 text-sm text-ink-soft">لا توجد أوقات متاحة في هذا اليوم. اختر يومًا آخر.</p>
          ) : (
            // a long day in three parts, so a time is found at a glance
            <div role="radiogroup" aria-label="الوقت" className="grid gap-2.5">
              {PARTS.map((part) => {
                const times = free.filter((t) => part.has(cairoHour(t)));
                return times.length === 0 ? null : (
                  <div key={part.label} className="grid gap-1.5">
                    <span className="text-[12px] font-bold text-ink-soft">{part.label} <span className="font-normal">({times.length})</span></span>
                    <div className="flex flex-wrap gap-1.5">
                      {times.map((t) => (
                        <button key={t} type="button" role="radio" aria-checked={picked === t} onClick={() => setStart(t)}
                          className={`tabular min-h-9 rounded-full border px-3 text-[13px] font-semibold transition motion-reduce:transition-none ${picked === t
                            ? "btn-gold"
                            : "border-gold-line bg-gold-tint/60 text-gold-ink hover:bg-gold-tint"}`}>
                          {cairoTime(new Date(t))}
                        </button>
                      ))}
                    </div>
                  </div>
                );
              })}
            </div>
          )}
          {slots.data && slots.data.calendar !== "ok" ? (
            <p className="text-xs text-orange-ink">تقويم المستشار غير متصل الآن: هذه الأوقات من ساعات العمل فقط، فتأكد من موعد المستشار قبل الحجز.</p>
          ) : null}
        </fieldset>

        <fieldset className={step}>
          <legend className="mb-1 px-1 text-[13px] font-bold text-ink-soft">
            الدفع{amount !== undefined ? <span className="font-semibold text-ink"> · المبلغ {amount.toLocaleString("en-US")} جنيه</span> : null}
          </legend>
          <div className="grid gap-2 sm:grid-cols-2">
            {PAID.map((p) => (
              <label key={p.value} className={choice}>
                <input type="radio" name="paid" className="sr-only" aria-label={p.label} checked={paid === p.value} onChange={() => setPaid(p.value)} />
                <span aria-hidden className={`mt-1 grid size-4 shrink-0 place-items-center rounded-full border-2 ${paid === p.value ? "border-gold bg-gold" : "border-line-strong"}`} />
                <span className="grid gap-0.5"><span className="font-bold">{p.label}</span><span className="text-[12px] text-ink-soft">{p.hint}</span></span>
              </label>
            ))}
          </div>
        </fieldset>

        <label className="flex cursor-pointer items-start gap-2.5 px-1 text-sm">
          <input type="checkbox" className="mt-1 size-4 accent-[#a87a48]" checked={tell} onChange={(e) => setTell(e.target.checked)} />
          <span><span className="font-semibold">أرسل تأكيد الحجز إلى العميل على واتساب</span>
            <span className="block text-[12px] text-ink-soft">بالنص المعتمد نفسه الذي يرسله حازم. يسمح واتساب بذلك فقط إذا راسل العميل المكتب خلال آخر 24 ساعة؛ وإلا يُحجز الموعد ويُطلب منك إبلاغه هاتفيًا.</span></span>
        </label>

        {picked ? (
          <p className="rounded-[14px] border border-gold-line bg-gold-tint/50 px-3 py-2 text-sm" role="status">
            <b>{s.label}</b> · {longDay(day)} الساعة <b className="tabular">{cairoTime(new Date(picked))}</b>
            {` · ${PAID.find((p) => p.value === paid)!.label}`}
          </p>
        ) : null}
        {error ? <p className="text-sm text-bad" role="alert">{error}</p> : null}
        <div className="flex flex-wrap gap-2">
          <Button type="submit" variant="primary" busy={add.isPending} disabled={!ready}>تأكيد الحجز</Button>
          <Button onClick={onClose}>إلغاء</Button>
        </div>
      </form>
    </Dialog>
  );
}
