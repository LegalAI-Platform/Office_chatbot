-- 0097_case_status_items_told: DECISIONS v1.122 (B-04.1). Ahmed Amin's test on the server (2026-12-16): after «المطلوب ده م» got
-- the requirements line, «المطلوب ده مطلوب مني انا اوفره ؟» got the same line again. The owner: «Yes, fix it». The items of his
-- case told one by one since his case was told (court, next_hearing…, comma-separated): one asked again goes the usual way
-- (the office), never the same answer twice. Null: none yet. Down: the column goes (one item may be told again, as before).

-- migrate:up
ALTER TABLE hazem.case_status_sessions ADD COLUMN items_told text;

-- migrate:down
ALTER TABLE hazem.case_status_sessions DROP COLUMN items_told;
