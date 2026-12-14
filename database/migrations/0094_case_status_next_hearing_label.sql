-- 0094_case_status_next_hearing_label: DECISIONS v1.121 (B-04.1). The owner (2026-12-15, in the Watheq chat: «اعمل الاتنين»):
-- Watheq's next_hearing.requirements is what is due at that hearing, often the court's or the lawyer's («النطق بالحكم»), not the
-- client's: «المطلوب: …» read as his job. Its line is now «في الجلسة الجاية: …» (and the code leaves it out on a case reserved
-- for judgment). Still a draft for the lawyer. Two statements: the «one active per key» index is checked per statement.

-- migrate:up
UPDATE hazem.approved_texts SET active = false WHERE key = 'case_status_requirements' AND active;
INSERT INTO hazem.approved_texts (key, version, text, max_chars, active, source, updated_by)
SELECT 'case_status_requirements', (SELECT COALESCE(max(v.version), 0) + 1 FROM hazem.approved_texts v WHERE v.key = 'case_status_requirements'),
       'في الجلسة الجاية: {{requirements}}', 300, true, 'DECISIONS v1.121 B-04.1 (draft)', 'owner: «اعمل الاتنين» 2026-12-15';

-- migrate:down
DELETE FROM hazem.approved_texts t WHERE t.key = 'case_status_requirements' AND t.updated_by = 'owner: «اعمل الاتنين» 2026-12-15'
  AND NOT EXISTS (SELECT 1 FROM hazem.turn_replies r WHERE r.text_key = t.key AND r.text_version = t.version);
UPDATE hazem.approved_texts SET active = false WHERE key = 'case_status_requirements' AND updated_by = 'owner: «اعمل الاتنين» 2026-12-15';
UPDATE hazem.approved_texts SET active = true WHERE key = 'case_status_requirements' AND version = 1;
