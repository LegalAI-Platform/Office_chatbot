-- 0099_case_status_writer: DECISIONS v1.122 (B-04.1). The owner (Ahmed Amin, 2026-12-16):
-- «نص القرار يروح للاي اي ويعمل بقى الاي اي رساله كويسه… بزرار. وهو مفتوح… بيروح للاي اي، وهو مقفول يبقى احنا شغالين زي ما
-- احنا شغالين دلوقتي», and «تمام، ابعت لوثق وابدأ».
-- hazem.case_status_writer: on, each case of the full answer is written by the AI from its facts, every value replaced by a
-- placeholder and checked by the code; anything wrong falls back to the approved texts. Off (the default): exactly as before.
-- ai_usage gets the kind «case_write».

-- migrate:up
ALTER TABLE hazem.ai_usage DROP CONSTRAINT ai_usage_kind_check;
ALTER TABLE hazem.ai_usage ADD CONSTRAINT ai_usage_kind_check CHECK (kind IN ('classify', 'write', 'review', 'simplify', 'case_write'));

INSERT INTO hazem.settings (key, value, description) VALUES
  ('hazem.case_status_writer', 'false',
   'v1.122 (B-04.1): the case answer written by the AI from Watheq''s facts (the decision''s text included), checked by the code; false = the approved texts as before')
ON CONFLICT (key) DO NOTHING;

-- migrate:down
DELETE FROM hazem.settings WHERE key = 'hazem.case_status_writer';
DELETE FROM hazem.ai_usage WHERE kind = 'case_write';
ALTER TABLE hazem.ai_usage DROP CONSTRAINT ai_usage_kind_check;
ALTER TABLE hazem.ai_usage ADD CONSTRAINT ai_usage_kind_check CHECK (kind IN ('classify', 'write', 'review', 'simplify'));
