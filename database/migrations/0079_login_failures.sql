-- migrate:up
-- Branch nehad (2026-11-14, security scan): five wrong passwords locked the whole account for 15 minutes, so anyone who knew a
-- username (the manager's, the maintenance account's) could keep it locked from anywhere. Now:
--   * five failures from one source (the client address) lock that source only, for 15 minutes; the person signing in from
--     their own device is not locked out by someone else;
--   * fifty failures in 15 minutes from anywhere lock the account itself (a guess spread over many addresses), as before;
--   * every count is one atomic statement (parallel guesses never outrun the limit).
CREATE TABLE hazem.panel_login_failures (
  user_id      uuid        NOT NULL REFERENCES hazem.panel_users (id) ON DELETE CASCADE,
  source       text        NOT NULL CHECK (char_length(source) BETWEEN 1 AND 64),
  failures     int         NOT NULL DEFAULT 0 CHECK (failures >= 0),
  locked_until timestamptz,
  updated_at   timestamptz NOT NULL DEFAULT now(),
  PRIMARY KEY (user_id, source)
);
COMMENT ON TABLE hazem.panel_login_failures IS 'Wrong passwords and codes per account and client address (0079): a source is locked, not the account.';

-- One wrong password or code: counts it for the source and the account; returns whether either is now locked.
CREATE FUNCTION hazem.panel_login_failed(p_user uuid, p_source text, p_per_source int, p_anywhere int, p_lock_minutes int, p_now timestamptz)
RETURNS jsonb LANGUAGE plpgsql SET search_path = hazem, pg_temp AS $$
DECLARE
  v_source_locked boolean;
  v_account_locked boolean;
BEGIN
  INSERT INTO hazem.panel_login_failures (user_id, source, failures, updated_at)
  VALUES (p_user, p_source, 1, p_now)
  ON CONFLICT (user_id, source) DO UPDATE
     SET failures = CASE WHEN panel_login_failures.locked_until > p_now THEN panel_login_failures.failures
                         WHEN panel_login_failures.updated_at < p_now - make_interval(mins => p_lock_minutes) THEN 1
                         ELSE panel_login_failures.failures + 1 END,
         updated_at = p_now;
  UPDATE hazem.panel_login_failures
     SET locked_until = p_now + make_interval(mins => p_lock_minutes), failures = 0
   WHERE user_id = p_user AND source = p_source AND failures >= p_per_source
  RETURNING true INTO v_source_locked;

  UPDATE hazem.panel_users
     SET failed_logins = CASE WHEN failed_logins + 1 >= p_anywhere THEN 0 ELSE failed_logins + 1 END,
         lockout_end = CASE WHEN failed_logins + 1 >= p_anywhere THEN p_now + make_interval(mins => p_lock_minutes) ELSE lockout_end END
   WHERE id = p_user
  RETURNING lockout_end > p_now INTO v_account_locked;
  RETURN jsonb_build_object('source_locked', coalesce(v_source_locked, false), 'account_locked', coalesce(v_account_locked, false));
END $$;

GRANT SELECT, INSERT, UPDATE, DELETE ON hazem.panel_login_failures TO office_api;
GRANT SELECT ON hazem.panel_login_failures TO office_readonly;
REVOKE ALL ON hazem.panel_login_failures FROM office_app;
GRANT EXECUTE ON FUNCTION hazem.panel_login_failed(uuid, text, int, int, int, timestamptz) TO office_api;
REVOKE ALL ON FUNCTION hazem.panel_login_failed(uuid, text, int, int, int, timestamptz) FROM PUBLIC;

-- migrate:down
DROP FUNCTION hazem.panel_login_failed(uuid, text, int, int, int, timestamptz);
DROP TABLE hazem.panel_login_failures;
