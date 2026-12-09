-- 0090_follow_up_window: DECISIONS v1.119 (TASK 22 Part A; the owner, 2026-12-09: «أنا إيه اللي بيفتح كلامي مع العميل؟ التمبلت…
-- وعشان برضو الناس اللي هناك يبقوا واصله لهم الفكرة، هنحط كاونتر كده بسيط يبين لهم هم الوقت ده يقدروا يردوا على العميل مانوال
-- ولا لا»; the plan: «ماشي، انا عايزك تنفذ»).
--
-- WhatsApp's 24 hours run from the client's last message (app.wa_contact_windows, n8n's). The API never reads schema app's tables
-- (the healthcheck's rule): as 0072 it gets one function that gives back only when each asked number's window ends, nothing else.
-- hazem.follow_ups: each «📩 ابعت رسالة متابعة» from Chatwoot (sent or not), for «once per silence» and the reports.

-- migrate:up
CREATE FUNCTION app.wa_window_until(p_wa_ids text[])
RETURNS TABLE (wa_id text, until timestamptz)
LANGUAGE sql STABLE SECURITY DEFINER SET search_path = app, pg_temp AS $$
  SELECT w.wa_id, w.last_inbound_at + interval '24 hours'
    FROM app.wa_contact_windows w
   WHERE w.wa_id = ANY (p_wa_ids[1:500])
$$;
REVOKE ALL ON FUNCTION app.wa_window_until(text[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION app.wa_window_until(text[]) TO office_api;

CREATE TABLE hazem.follow_ups (
  id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  wa_id           text NOT NULL CHECK (wa_id ~ '^([0-9]{8,15}|[A-Z]{2}\.[A-Za-z0-9.]{1,140})$'), -- a number or a BSUID (0039, 0084)
  conversation_id bigint NOT NULL,
  by_user         bigint,                       -- the Chatwoot user who asked (null: unknown)
  asked_at        timestamptz NOT NULL DEFAULT now(),
  outcome         text NOT NULL CHECK (outcome IN ('sent', 'window_open', 'already_sent', 'failed')),
  template        text,
  error_code      text CHECK (length(error_code) <= 80)
);
CREATE INDEX follow_ups_wa_id_idx ON hazem.follow_ups (wa_id, asked_at DESC);
GRANT SELECT, INSERT ON hazem.follow_ups TO office_api;
GRANT SELECT ON hazem.follow_ups TO office_readonly;

-- The window label each Chatwoot conversation shows now, so the worker calls Chatwoot only when it changes.
ALTER TABLE hazem.chatwoot_threads ADD COLUMN window_label text;

-- follow_up_failed: the template could not go out (not approved yet, no payment method, a refused send): the office calls.
ALTER TABLE hazem.staff_tasks DROP CONSTRAINT staff_tasks_type_check;
ALTER TABLE hazem.staff_tasks ADD CONSTRAINT staff_tasks_type_check CHECK (type IN (
  'existing_client_message', 'late_reschedule', 'refund', 'price_quote', 'discount_request',
  'complaint', 'human_requested', 'safety_alert',
  'lawyer_direct_message', 'external_contact', 'unclear_message', 'urgent_request',
  'service_request', 'reschedule_or_cancel',
  'booking_unavailable', 'booking_cancelled', 'booking_message_failed', 'calendar_conflict', 'office_cancelled',
  'service_pricing', 'service_unpaid',
  'urf_review', 'urf_documents_missing', 'urf_help',
  'reminder_failed', 'office_info_missing',
  'service_question', 'payment_review_due',
  'rating_low', 'urgent_call_failed', 'urgent_call_unanswered',
  'appointment_unmarked', 'urgent_call',
  'attached_message', 'follow_up_failed'));

-- migrate:down
ALTER TABLE hazem.staff_tasks DROP CONSTRAINT staff_tasks_type_check;
ALTER TABLE hazem.staff_tasks ADD CONSTRAINT staff_tasks_type_check CHECK (type IN (
  'existing_client_message', 'late_reschedule', 'refund', 'price_quote', 'discount_request',
  'complaint', 'human_requested', 'safety_alert',
  'lawyer_direct_message', 'external_contact', 'unclear_message', 'urgent_request',
  'service_request', 'reschedule_or_cancel',
  'booking_unavailable', 'booking_cancelled', 'booking_message_failed', 'calendar_conflict', 'office_cancelled',
  'service_pricing', 'service_unpaid',
  'urf_review', 'urf_documents_missing', 'urf_help',
  'reminder_failed', 'office_info_missing',
  'service_question', 'payment_review_due',
  'rating_low', 'urgent_call_failed', 'urgent_call_unanswered',
  'appointment_unmarked', 'urgent_call',
  'attached_message'));
ALTER TABLE hazem.chatwoot_threads DROP COLUMN window_label;
DROP TABLE hazem.follow_ups;
REVOKE EXECUTE ON FUNCTION app.wa_window_until(text[]) FROM office_api;
DROP FUNCTION app.wa_window_until(text[]);
