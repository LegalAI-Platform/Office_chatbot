-- 0095_case_status_testers: DECISIONS v1.122 (B-04.1). The owner (Ahmed Amin, 2026-12-15, in the Watheq chat: «Yes, testers
-- only»): the case question can be tried on the live server before it opens to every client. hazem.case_status stays off; the
-- senders named here get the case question all the same (the switch on: everyone, as v1.121). Comma-separated, as
-- hazem.recipients: a number as WhatsApp sends it («2010…», no + or 0), a BSUID, or «@username». Empty (the default): nobody.

-- migrate:up
INSERT INTO hazem.settings (key, value, description) VALUES
  ('hazem.case_status_testers', '',
   'v1.122 (B-04.1): comma-separated wa_id list (or @username) that gets «قضيتي وصلت لإيه» from Watheq while hazem.case_status is false (a test on the live server); empty = nobody')
ON CONFLICT (key) DO NOTHING;

-- migrate:down
DELETE FROM hazem.settings WHERE key = 'hazem.case_status_testers';
