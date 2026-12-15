-- 0096_case_status_told: DECISIONS v1.122 (B-04.1). Ahmed Amin's test on the server (2026-12-15): after his case was told him,
-- «ايه ده ازاي حصل كده» and his complaint each got the same case again. The owner: «صلّح التكرار بعد الرد». A session whose
-- cases were just told is now 'told': for 30 minutes his words about them go the usual way (B-04: the office), never the same
-- answer again. The button «📁 أنا موكل حالي» still tells them again. Down: 'told' rows become 'none' (as before).

-- migrate:up
ALTER TABLE hazem.case_status_sessions DROP CONSTRAINT case_status_sessions_step_check;
ALTER TABLE hazem.case_status_sessions ADD CONSTRAINT case_status_sessions_step_check
  CHECK (step IN ('none', 'asklast4', 'askphone', 'pickcase', 'told'));

-- migrate:down
UPDATE hazem.case_status_sessions SET step = 'none' WHERE step = 'told';
ALTER TABLE hazem.case_status_sessions DROP CONSTRAINT case_status_sessions_step_check;
ALTER TABLE hazem.case_status_sessions ADD CONSTRAINT case_status_sessions_step_check
  CHECK (step IN ('none', 'asklast4', 'askphone', 'pickcase'));
