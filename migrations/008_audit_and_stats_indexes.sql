-- Migration 008: index for fast reverse-chronological admin audit log queries and daily statistics. Safe to re-run.
BEGIN;

CREATE INDEX IF NOT EXISTS ix_audit_logs_when ON audit_logs ("when" DESC);
CREATE INDEX IF NOT EXISTS ix_audit_logs_action_when ON audit_logs (action, "when" DESC);
CREATE INDEX IF NOT EXISTS ix_ledger_entries_type_created ON ledger_entries (type, created_at DESC);

COMMIT;
