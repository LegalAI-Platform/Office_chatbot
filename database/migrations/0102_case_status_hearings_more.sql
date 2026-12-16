-- 0102_case_status_hearings_more: DECISIONS v1.122. The owner (Ahmed Amin, 2026-12-17: «افرض مثلا في 30 جلسة»): the list of his
-- hearings holds the last 10 only, and under it, when there are older ones, a line that is right for any number («(دي آخر 10 جلسة)»
-- was wrong Arabic). «نفذ اللي اتفقنا عليه». A draft, as the other case_status texts.

-- migrate:up
UPDATE hazem.approved_texts SET active = false WHERE key = 'case_status_h_more' AND version = 1;
INSERT INTO hazem.approved_texts (key, version, text, max_chars, active, source, updated_by) VALUES
  ('case_status_h_more', 2, '(دي آخر الجلسات بس، فيه أقدم منهم)', 300, true, 'DECISIONS v1.122 (draft)',
   'owner: «نفذ اللي اتفقنا عليه» 2026-12-17')
ON CONFLICT (key, version) DO NOTHING;

-- migrate:down
UPDATE hazem.approved_texts SET active = false WHERE key = 'case_status_h_more' AND version = 2;
DELETE FROM hazem.approved_texts t WHERE t.key = 'case_status_h_more' AND t.version = 2
  AND NOT EXISTS (SELECT 1 FROM hazem.turn_replies r WHERE r.text_key = t.key AND r.text_version = t.version);
UPDATE hazem.approved_texts SET active = true WHERE key = 'case_status_h_more' AND version = 1;
