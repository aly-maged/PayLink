-- Migration 004: lets support unblock an account without the last minute of payments re-triggering the velocity rule.
-- Payments created before this moment are not counted by the velocity rule. Safe to re-run.
ALTER TABLE users ADD COLUMN IF NOT EXISTS velocity_reset_at timestamptz NULL;
