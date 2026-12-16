-- 0101_case_status_first_ask: DECISIONS v1.122 (B-04.1). The owner's test (Ahmed Amin, 2026-12-17): «قضيتي بتاعت يوم 16/11 حصل فيها
-- ايه» got the question for his digits, then his case in general, not that hearing. «Yes, fix it»: what he asked first (a hearing,
-- an item) is kept with the question and answered once he is proved; it cannot be answered → his case in general, as before.

-- migrate:up
ALTER TABLE hazem.case_status_sessions ADD COLUMN first_ask jsonb;

-- migrate:down
ALTER TABLE hazem.case_status_sessions DROP COLUMN first_ask;
