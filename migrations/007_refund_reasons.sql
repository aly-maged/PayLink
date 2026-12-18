-- Migration 007: customer refund request and support decision reasons (FR-27). Safe to re-run.
BEGIN;

ALTER TABLE refunds ADD COLUMN IF NOT EXISTS request_reason varchar(240) NULL;
ALTER TABLE refunds ADD COLUMN IF NOT EXISTS decision_reason varchar(240) NULL;

COMMIT;
