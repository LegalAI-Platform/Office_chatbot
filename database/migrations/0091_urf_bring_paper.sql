-- migrate:up
-- DECISIONS v1.119 (TASK 22 Part C; the owner, 2026-12-09: «لو هي مطلقة أو أرملة في الجواز العرفي. لازم يكون في وثيقة…
-- لا بلاش تقول لها تبعت… تجيبها المكتب… لو هي مطلقة يبقى في كده تنبيه»; the plan: «ماشي، انا عايزك تنفذ»).
--   urf_bring_paper: said once when the turn makes the wife divorced, khul'd or a widow, before the next question.
--     {{paper}}: «مستند الطلاق أو حكم الخلع» or «شهادة وفاة الزوج السابق» (UrfCase.Paper).
--   urf_paper_at_office: after urf_send_documents (which no longer names that paper), so it is never sent as a picture.
--     Worded without «ه / ها» because {{paper}} is masculine or feminine.

INSERT INTO hazem.approved_texts (key, version, text, max_chars, active, source, updated_by) VALUES
  ('urf_bring_paper', 1, 'تمام 🙏 يوم الميعاد لازم تجيبوا معاكم المكتب {{paper}}.', 300, true,
   'DECISIONS v1.119 B-11', 'owner: «ماشي، انا عايزك تنفذ» 2026-12-09'),
  ('urf_paper_at_office', 1, 'ومش محتاج تبعت هنا {{paper}}، كفاية تجيبوا الأصل معاكم المكتب يوم الميعاد.', 300, true,
   'DECISIONS v1.119 B-11', 'owner: «ماشي، انا عايزك تنفذ» 2026-12-09')
ON CONFLICT (key, version) DO NOTHING;

-- migrate:down
DELETE FROM hazem.approved_texts t WHERE t.source = 'DECISIONS v1.119 B-11'
   AND NOT EXISTS (SELECT 1 FROM hazem.turn_replies r WHERE r.text_key = t.key AND r.text_version = t.version);
UPDATE hazem.approved_texts SET active = false WHERE source = 'DECISIONS v1.119 B-11';
