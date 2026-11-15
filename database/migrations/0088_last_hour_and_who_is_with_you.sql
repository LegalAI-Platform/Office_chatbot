-- migrate:up
-- DECISIONS v1.117 (the owner, 2026-11-15, on the plan with its texts: «تمام نفّذ»).
--   office_answers_last_hour: B-06's line in the office's last hour (19:00–20:00 on the server). Of v1.115's line at 19:10
--   («المكتب بيرد من 10 الصبح لـ 8 بالليل… بكرة») the owner said «ماشي، انا موافق»: the office is still open, so someone may
--   answer today, else tomorrow at the opening. {{closes}} and {{opens}}: the office's hours as said. Word for word.
--   staff_joined: before a staff member's first reply from Chatwoot, who is with the client now. The owner: «في رسالة كده مثلا
--   تقول له معاك… موظف اسمه محمد مثلا من مكتب سعد فتحي سعد». {{name}}: the staff member's first name from the panel.
--   hazem_back: when the conversation goes back to Hazem («🤖 رجّع لحازم» in Chatwoot, or 12 hours after the staff's last
--   message): «ولما يرجع لحازم برضو نفس الكلام». It never says Hazem is a person or an assistant (v1.93).

INSERT INTO hazem.approved_texts (key, version, text, max_chars, active, source, updated_by) VALUES
  ('office_answers_last_hour', 1, 'المكتب بيرد لحد {{closes}}، ولو محدش لحق يرد النهارده، حد من المكتب هيرد على حضرتك هنا بكرة من الساعة {{opens}} 🙏', 300, true,
   'DECISIONS v1.117 B-06', 'owner: «تمام نفّذ» 2026-11-15'),
  ('staff_joined', 1, 'معاك {{name}} من مكتب المستشار سعد فتحي سعد للمحاماة 👋', 300, true,
   'DECISIONS v1.117 B-12', 'owner: «تمام نفّذ» 2026-11-15'),
  ('hazem_back', 1, 'معاك حازم تاني من مكتب المستشار سعد فتحي سعد للمحاماة 🙏 لو محتاج أي حاجة، اكتبلي هنا.', 300, true,
   'DECISIONS v1.117 B-12', 'owner: «تمام نفّذ» 2026-11-15')
ON CONFLICT (key, version) DO NOTHING;

-- migrate:down
DELETE FROM hazem.approved_texts t WHERE t.source IN ('DECISIONS v1.117 B-06', 'DECISIONS v1.117 B-12')
   AND NOT EXISTS (SELECT 1 FROM hazem.turn_replies r WHERE r.text_key = t.key AND r.text_version = t.version);
UPDATE hazem.approved_texts SET active = false WHERE source IN ('DECISIONS v1.117 B-06', 'DECISIONS v1.117 B-12');
