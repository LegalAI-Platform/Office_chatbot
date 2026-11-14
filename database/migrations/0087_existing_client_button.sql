-- migrate:up
-- DECISIONS v1.116 (the owner, 2026-11-14: «كنت عايز اضيف زرار موكل حالي… بحيث ان لما يدوس عليه يتبعت على طول مهمة ان في حد
-- عايز يكلم موظف في المكتب»; its place, «1»: the welcome's third button; on the plan with its texts, «1»: «تمام نفّذ»).
--   btn_existing_client: the welcome's third button (also under «أهلًا بحضرتك تاني» and «أنا حازم…»), and the first of two under
--   the listed client's «حضرتك بتتابع موضوع قائم مع المكتب…؟» (B-04: he never sees the welcome). WhatsApp: 20 letters at most.
--   existing_client_follow: Hazem's answer to it, word for word. No AI: a current client's task at once (his own staff member's
--   when his number is on the list, B-14), and with Chatwoot on the conversation goes to the office, as «أكلم حد من المكتب».
--   It never says he is a client (B-04). Outside the office's hours, office_answers_later follows it (v1.115).
--   Either one off in «النصوص»: the welcome has its two buttons and the question none, as before.

INSERT INTO hazem.approved_texts (key, version, text, max_chars, active, source, updated_by) VALUES
  ('btn_existing_client', 1, '📁 أنا موكل حالي', 20, true,
   'DECISIONS v1.116 B-01.1', 'owner: «تمام نفّذ» 2026-11-14'),
  ('existing_client_follow', 1, 'تمام، بلّغت المكتب إن حضرتك عايز تتابع موضوعك، وحد من المكتب هيرد على حضرتك هنا. ولو تحب، اكتبلي اسم حضرتك وموضوع القضية عشان اللي هيرد يبقى عارف 🙏', 300, true,
   'DECISIONS v1.116 B-04', 'owner: «تمام نفّذ» 2026-11-14')
ON CONFLICT (key, version) DO NOTHING;

-- migrate:down
DELETE FROM hazem.approved_texts t WHERE t.source IN ('DECISIONS v1.116 B-01.1', 'DECISIONS v1.116 B-04')
   AND NOT EXISTS (SELECT 1 FROM hazem.turn_replies r WHERE r.text_key = t.key AND r.text_version = t.version);
UPDATE hazem.approved_texts SET active = false WHERE source IN ('DECISIONS v1.116 B-01.1', 'DECISIONS v1.116 B-04');
