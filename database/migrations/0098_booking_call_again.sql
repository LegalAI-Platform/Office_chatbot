-- 0098_booking_call_again: DECISIONS v1.122. Moaz's chat on the server (2026-12-16). While the call question waited (WhatsApp,
-- FaceTime, a normal call), «الميعاد امته، انا متاح الان» got booking_step_again: «اختار من اللي تحت 👇 أو اكتبلي اليوم والساعة».
-- That sentence is for the times, and under it were the call buttons, so he asked «فين المواعيد» and was handed to the office.
-- Owner's approval (Ahmed Amin, «Yes, fix it» to «حازم يقوله بوضوح إن المواعيد هتظهر بعد ما يختار»): under the call question
-- the step comes back with this text; the next time, the office takes it, as booking_step_again does.

-- migrate:up
INSERT INTO hazem.approved_texts (key, version, text, max_chars, active, source, updated_by) VALUES
  ('booking_call_again', 1, 'علشان أوريك المواعيد الفاضية، اختار الأول المستشار يكلم حضرتك على إيه من اللي تحت 👇', 300, true,
   'DECISIONS v1.122', 'owner approval 2026-12-16 (v1.122)')
ON CONFLICT (key, version) DO NOTHING;

-- migrate:down
UPDATE hazem.approved_texts SET active = false WHERE updated_by = 'owner approval 2026-12-16 (v1.122)';
DELETE FROM hazem.approved_texts t WHERE t.updated_by = 'owner approval 2026-12-16 (v1.122)'
  AND NOT EXISTS (SELECT 1 FROM hazem.turn_replies r WHERE r.text_key = t.key AND r.text_version = t.version);
