-- 0100_case_status_hearings: DECISIONS v1.122 (B-04.1). The owner (Ahmed Amin, 2026-12-16): «حصل ايه في جلسة 12/12؟», «موافق اشتغل
-- علي اللي اتفقنا عليه», «اعمل الصح». His case just told, he names one hearing (its date, «اللي قبلها», «أول جلسة») or asks for them
-- all: Hazem answers from Watheq's «hearings». Not found, found twice, or asked again: the office, as before.
-- hearing_told: the hearing he was told last («اللي قبلها» counts back from it; the same one again goes to the office).
-- The texts are drafts for the owner's and the lawyer's approval, as the case_status_* texts of 0093.

-- migrate:up
ALTER TABLE hazem.case_status_sessions ADD COLUMN hearing_told text;

INSERT INTO hazem.approved_texts (key, version, text, max_chars, active, source, updated_by) VALUES
  ('case_status_h_one', 1, 'جلسة يوم {{date}}: {{decision}}', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_title', 1, 'الجلسات اللي فاتت:', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_line', 1, '• {{date}}: {{decision}}', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_more', 1, '(دي آخر {{count}} جلسة)', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_footer', 1, 'لو عايز تعرف تفاصيل جلسة منهم، اكتب تاريخها.', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_adjourned', 1, 'اتأجلت', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_reserved', 1, 'اتحجزت للحكم', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_expert', 1, 'اتحالت للخبير', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_reopened', 1, 'رجعت للمرافعة', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_transferred', 1, 'اتحالت لمحكمة تانية', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_judgment', 1, 'صدر الحكم', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_struck_off', 1, 'اتشطبت', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_stayed', 1, 'اتوقفت', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16'),
  ('case_status_h_other', 1, 'اتسجّل فيها قرار', 300, true, 'DECISIONS v1.122 (draft)', 'owner: «موافق اشتغل علي اللي اتفقنا عليه» 2026-12-16')
ON CONFLICT (key, version) DO NOTHING;

-- migrate:down
UPDATE hazem.approved_texts SET active = false WHERE key LIKE 'case_status_h\_%';
DELETE FROM hazem.approved_texts t WHERE t.key LIKE 'case_status_h\_%'
  AND NOT EXISTS (SELECT 1 FROM hazem.turn_replies r WHERE r.text_key = t.key AND r.text_version = t.version);
ALTER TABLE hazem.case_status_sessions DROP COLUMN hearing_told;
