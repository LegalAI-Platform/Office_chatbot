-- migrate:up
-- DECISIONS v1.118 (the owner, 2026-11-16, of «قوايم البانل بتقبل أرقام بس… اي الحل», on the plan: «1»). A client who writes with
-- a WhatsApp username comes with a key instead of a number («EG.…», migration 0039; Chatwoot's copy since 0084). He may be on
-- the office's lists too (blocked, lawyer_direct, existing_client): the panel adds him from his task, never by typing a key, and
-- Hazem finds him there as he finds a number. The same key as hazem.chatwoot_inbound's (0084).
ALTER TABLE hazem.list_entries DROP CONSTRAINT list_entries_wa_id_check;
ALTER TABLE hazem.list_entries ADD CONSTRAINT list_entries_wa_id_check
  CHECK (wa_id ~ '^([0-9]{8,15}|[A-Z]{2}\.[A-Za-z0-9.]{1,140})$');

-- migrate:down
DELETE FROM hazem.list_entries WHERE wa_id !~ '^[0-9]{8,15}$';
ALTER TABLE hazem.list_entries DROP CONSTRAINT list_entries_wa_id_check;
ALTER TABLE hazem.list_entries ADD CONSTRAINT list_entries_wa_id_check CHECK (wa_id ~ '^[0-9]{8,15}$');
