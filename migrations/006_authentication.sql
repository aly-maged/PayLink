-- Migration 006: real authentication, staff management, verification workflow, append-only audit/ledger.
-- Passwords are stored only as salted PBKDF2 hashes (never plaintext). Applied once by migrations/run.sh.
BEGIN;

ALTER TABLE users ADD COLUMN IF NOT EXISTS email varchar(254) NULL;
ALTER TABLE users ADD COLUMN IF NOT EXISTS password_hash text NULL;
ALTER TABLE users ADD COLUMN IF NOT EXISTS status varchar(16) NOT NULL DEFAULT 'ACTIVE';
ALTER TABLE users ADD COLUMN IF NOT EXISTS must_change_password boolean NOT NULL DEFAULT false;
ALTER TABLE users ADD COLUMN IF NOT EXISTS failed_login_count integer NOT NULL DEFAULT 0;
ALTER TABLE users ADD COLUMN IF NOT EXISTS locked_until timestamptz NULL;
ALTER TABLE users ADD COLUMN IF NOT EXISTS last_login_at timestamptz NULL;
-- Incremented on logout / disable / password change: every token issued before that moment stops working.
ALTER TABLE users ADD COLUMN IF NOT EXISTS token_version integer NOT NULL DEFAULT 0;
ALTER TABLE users ADD COLUMN IF NOT EXISTS updated_at timestamptz NOT NULL DEFAULT now();

-- Email/password registration does not need a phone number any more (UNIQUE still applies to real numbers).
ALTER TABLE users ALTER COLUMN phone_number DROP NOT NULL;

ALTER TABLE users ADD CONSTRAINT ck_users_status CHECK (status IN ('ACTIVE','DISABLED'));
ALTER TABLE users ADD CONSTRAINT ck_users_login_needs_email CHECK (password_hash IS NULL OR email IS NOT NULL);
CREATE UNIQUE INDEX IF NOT EXISTS ux_users_email ON users (lower(email)) WHERE email IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_users_role_status ON users (role, status);

-- The accounts seeded by migrations 002/003 have well-known ids and no credentials. They can never log in;
-- disabling them also keeps them out of the "last active administrator" count.
UPDATE users SET status = 'DISABLED'
WHERE id IN ('00000000-0000-0000-0000-0000000000a1', '00000000-0000-0000-0000-0000000000a2')
  AND password_hash IS NULL;

CREATE TABLE IF NOT EXISTS verification_requests (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users(id),
    status varchar(12) NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING','APPROVED','REJECTED')),
    note varchar(240) NULL,
    decided_by uuid NULL REFERENCES users(id),
    decision_reason varchar(240) NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    decided_at timestamptz NULL
);
-- A customer can have only one open request.
CREATE UNIQUE INDEX IF NOT EXISTS ux_verification_requests_pending ON verification_requests (user_id) WHERE status = 'PENDING';
CREATE INDEX IF NOT EXISTS ix_verification_requests_status ON verification_requests (status, created_at);

-- Audit rows and ledger rows are append-only: any UPDATE, DELETE or TRUNCATE is refused by the database itself.
CREATE OR REPLACE FUNCTION paylink_block_mutation() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION '% is append-only: % is not allowed', TG_TABLE_NAME, TG_OP USING ERRCODE = 'integrity_constraint_violation';
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_audit_logs_append_only ON audit_logs;
CREATE TRIGGER trg_audit_logs_append_only BEFORE UPDATE OR DELETE ON audit_logs
    FOR EACH ROW EXECUTE FUNCTION paylink_block_mutation();
DROP TRIGGER IF EXISTS trg_audit_logs_no_truncate ON audit_logs;
CREATE TRIGGER trg_audit_logs_no_truncate BEFORE TRUNCATE ON audit_logs
    FOR EACH STATEMENT EXECUTE FUNCTION paylink_block_mutation();

DROP TRIGGER IF EXISTS trg_ledger_entries_append_only ON ledger_entries;
CREATE TRIGGER trg_ledger_entries_append_only BEFORE UPDATE OR DELETE ON ledger_entries
    FOR EACH ROW EXECUTE FUNCTION paylink_block_mutation();

COMMIT;
