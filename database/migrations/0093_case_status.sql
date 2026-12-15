-- 0093_case_status: DECISIONS v1.121 (B-04.1). The owners (Ahmed Amin, 2026-12-15: «موافق، ابدأ»; Mohamed Emad agreed, as Ahmed
-- relayed it the same day, and confirmed it himself: «أيوه، وافقت») open one exception to B-04: «قضيتي وصلت لإيه» is answered from Watheq, the office's case system,
-- once the client proves who he is (the last 4 digits of his national ID; a sender whose WhatsApp hides his number, also the phone
-- the office has, the first time only).
--
-- hazem.case_status_sessions: where each sender is in that question (the digits asked, his phone asked, which case), Watheq's
-- short token (5 minutes) and, only while he picks one of 3 or more, the cases shown. Never his digits or his phone.
-- hazem.case_status (setting): off by default. Off, or any of the texts below off in «النصوص»: B-04 exactly as before.
-- The texts are DRAFTS for the lawyer's review (source says so); every word the client reads is one of them, filled with
-- Watheq's values. ai_usage gets the kind «simplify»: a decision of kind «أخرى» said in plain words (no number or date sent).

-- migrate:up
CREATE TABLE hazem.case_status_sessions (
  wa_id       text PRIMARY KEY CHECK (wa_id ~ '^([0-9]{8,15}|[A-Z]{2}\.[A-Za-z0-9.]{1,140})$'), -- a number or a BSUID (0039, 0084)
  step        text NOT NULL CHECK (step IN ('none', 'asklast4', 'askphone', 'pickcase')),
  linked      boolean NOT NULL DEFAULT false,  -- Watheq matched this sender once (a hidden number's phone is not asked again)
  token       text CHECK (length(token) <= 2000),
  token_until timestamptz,
  cases       jsonb,                           -- only while he picks a case
  asked       int NOT NULL DEFAULT 0 CHECK (asked >= 0),
  updated_at  timestamptz NOT NULL DEFAULT now()
);
GRANT SELECT, INSERT, UPDATE, DELETE ON hazem.case_status_sessions TO office_api;

ALTER TABLE hazem.ai_usage DROP CONSTRAINT ai_usage_kind_check;
ALTER TABLE hazem.ai_usage ADD CONSTRAINT ai_usage_kind_check CHECK (kind IN ('classify', 'write', 'review', 'simplify'));

INSERT INTO hazem.settings (key, value, description) VALUES
  ('hazem.case_status', 'false',
   'v1.121 (B-04.1): «قضيتي وصلت لإيه» answered from Watheq after the client proves who he is (needs WATHEQ_BASE_URL and WATHEQ_API_KEY); false = B-04 as before')
ON CONFLICT (key) DO NOTHING;

INSERT INTO hazem.approved_texts (key, version, text, max_chars, active, source, updated_by) VALUES
  ('case_status_ask_last4', 1, 'عشان أقولك آخر أخبار قضيتك، اكتبلي آخر 4 أرقام من الرقم القومي بتاعك 🔒', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_ask_last4_again', 1, 'محتاج آخر 4 أرقام بس من الرقم القومي، أرقام من غير حروف 🙏', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_ask_phone', 1, 'عشان أقولك آخر أخبار قضيتك، اكتبلي رقم الموبايل المسجل عند المكتب، وآخر 4 أرقام من الرقم القومي بتاعك 🔒', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_ask_phone_again', 1, 'محتاج رقم الموبايل المسجل عند المكتب (11 رقم)، وآخر 4 أرقام من الرقم القومي، في نفس الرسالة 🙏', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_no_match', 1, 'البيانات دي مش مطابقة للي عند المكتب. فاضل {{left}}، اكتبها تاني.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_no_tries', 1, 'معلش، مقدرتش أتأكد من البيانات. لو حابب، اكتب «أكلم المحامي» وهنوصّلك بالمكتب.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_locked', 1, 'المحاولات خلصت. تقدر تحاول تاني بعد {{minutes}} دقيقة، أو اكتب «أكلم المحامي».', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_ambiguous', 1, 'برجاء التواصل مع المكتب مباشرة.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_no_cases', 1, 'مفيش قضايا متسجلة لحضرتك عندنا دلوقتي. لو حابب تعرف أكتر، اكتب «أكلم المحامي».', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_which', 1, 'تقصد أنهي قضية؟ اختار من القايمة أو اكتب رقمها:
{{cases}}', 600, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_list_button', 1, 'القضايا', 20, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_reply', 1, '{{cases}}', 600, true, 'DECISIONS v1.121 B-04.1 (draft): the case blocks, each made of the texts below', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_title', 1, 'قضية {{case_number}} – {{court}}', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_title_no_court', 1, 'قضية {{case_number}}', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_file_title', 1, 'ملف رقم {{file_number}} – {{court}}', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_file_title_no_court', 1, 'ملف رقم {{file_number}}', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_session', 1, 'جلسة يوم {{date}}:', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_adjourned', 1, 'اتأجلت لجلسة يوم {{next_date}} الساعة {{time}}.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_adjourned_no_time', 1, 'اتأجلت لجلسة يوم {{next_date}}.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_reserved', 1, 'اتحجزت للحكم، والحكم هيصدر يوم {{next_date}}.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_expert', 1, 'اتحالت للخبير، وجلسة الخبير يوم {{next_date}}.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_reopened', 1, 'المحكمة رجّعت القضية للمرافعة، والجلسة الجاية يوم {{next_date}}.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_transferred', 1, 'المحكمة اتحكمت بعدم اختصاصها، والقضية اتحالت لمحكمة تانية. هنبلّغك بميعاد الجلسة الجديدة أول ما يتحدد.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_judgment', 1, 'صدر الحكم في القضية.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_struck_off', 1, 'القضية اتشطبت.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_stayed', 1, 'المحكمة وقفت نظر الدعوى مؤقتاً.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_other_fallback', 1, 'اتسجّل قرار في جلستك. للتفاصيل اكتب أكلم المحامي', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_requirements', 1, 'المطلوب: {{requirements}}', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_suggest_lawyer', 1, 'لو حابب تعرف الخطوة الجاية وإيه الحلول المتاحة، اكتب «أكلم المحامي» وهنوصّلك بيه.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_awaiting', 1, 'جلستك كانت يوم {{date}}، والقرار لسه ماتسجّلش. اسأل تاني بكرة، أو اكتب أكلم المحامي', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_no_session', 1, 'مفيش جلسة متسجلة للقضية دي لسه. لو حابب تعرف أكتر، اكتب «أكلم المحامي».', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_next', 1, 'الجلسة الجاية يوم {{date}} الساعة {{time}}.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15'),
  ('case_status_next_no_time', 1, 'الجلسة الجاية يوم {{date}}.', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «موافق، ابدأ» 2026-12-15')
ON CONFLICT (key, version) DO NOTHING;

-- migrate:down
DELETE FROM hazem.approved_texts t WHERE t.key LIKE 'case_status\_%'
   AND NOT EXISTS (SELECT 1 FROM hazem.turn_replies r WHERE r.text_key = t.key AND r.text_version = t.version);
UPDATE hazem.approved_texts SET active = false WHERE key LIKE 'case_status\_%';
DELETE FROM hazem.settings WHERE key = 'hazem.case_status';
DELETE FROM hazem.ai_usage WHERE kind = 'simplify';
ALTER TABLE hazem.ai_usage DROP CONSTRAINT ai_usage_kind_check;
ALTER TABLE hazem.ai_usage ADD CONSTRAINT ai_usage_kind_check CHECK (kind IN ('classify', 'write', 'review'));
DROP TABLE hazem.case_status_sessions;
