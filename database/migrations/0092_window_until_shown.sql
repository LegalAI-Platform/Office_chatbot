-- 0092_window_until_shown: DECISIONS v1.120 (the owner, 2026-12-09: «هُم بيركّزوا أكتر على الchat… عايزها تكون موجودة في الchat
-- بشكل كبير»; «اعمل الاتنين»). The end of WhatsApp's 24 hours each Chatwoot conversation shows now («الرد مفتوح لحد» and the
-- countdown inside Chatwoot), so the worker updates it when the client writes again while the window is open (the label stays
-- green, but the end moves), not only when the label changes.

-- migrate:up
ALTER TABLE hazem.chatwoot_threads ADD COLUMN window_until timestamptz;

-- migrate:down
ALTER TABLE hazem.chatwoot_threads DROP COLUMN window_until;
