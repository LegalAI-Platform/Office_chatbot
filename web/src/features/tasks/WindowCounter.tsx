// v1.119 (TASK 22 2.3; the owner: «هنحط كاونتر كده بسيط يبين لهم هم الوقت ده يقدروا يردوا على العميل مانوال ولا لا»).
// WhatsApp lets a reply out only within 24 hours of the client's last message; after that only the follow-up template, sent
// from Chatwoot («📩 ابعت رسالة متابعة»). The time comes from the API once a minute; the counter ticks on the page.
import { useEffect, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { api } from "../../shared/api/client";
import { Icon } from "../../shared/ui/Icon";

const SOON_MS = 2 * 60 * 60 * 1000;

/** «5 س 12 د», «45 د», «أقل من دقيقة». */
export function left(ms: number): string {
  const minutes = Math.floor(ms / 60_000);
  if (minutes < 1) return "أقل من دقيقة";
  const h = Math.floor(minutes / 60);
  const m = minutes % 60;
  return h > 0 ? `${h} س ${m} د` : `${m} د`;
}

export function WindowCounter({ taskId }: { taskId: string }) {
  const q = useQuery({
    queryKey: ["chatwoot-window", taskId],
    queryFn: () => api<{ until: string | null }>("GET", `/chatwoot/window?taskId=${encodeURIComponent(taskId)}`),
    refetchInterval: 60_000,
  });
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const t = setInterval(() => setNow(Date.now()), 30_000);
    return () => clearInterval(t);
  }, []);

  if (!q.data) return null;
  const until = q.data.until ? Date.parse(q.data.until) : NaN;
  const ms = until - now;

  if (!(ms > 0)) {
    return (
      <p className="flex items-start gap-2 rounded-[12px] bg-red-bg px-3 py-2.5 text-[13px] text-red-ink" role="status" aria-label="نافذة واتساب">
        <Icon name="lock" className="mt-0.5 size-4 shrink-0" />
        <span>🔒 الشات مقفول: مرّ أكتر من 24 ساعة على آخر رسالة من العميل. ابعت «📩 رسالة متابعة» من Chatwoot، وأول ما يرد تقدر تكتب له عادي.</span>
      </p>
    );
  }

  const soon = ms <= SOON_MS;
  return (
    <p className={`flex items-start gap-2 rounded-[12px] px-3 py-2.5 text-[13px] ${soon ? "bg-orange-bg text-orange-ink" : "bg-green-bg text-green-ink"}`}
      role="status" aria-label="نافذة واتساب">
      <Icon name="clock" className="mt-0.5 size-4 shrink-0" />
      <span>⏳ الرد اليدوي مفتوح: باقي <strong className="tabular">{left(ms)}</strong></span>
    </p>
  );
}
