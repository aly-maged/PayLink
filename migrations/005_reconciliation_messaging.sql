-- Migration 005: settlement reconciliation (FR-26, hard case 7), transactional outbox and consumer inbox.
-- Safe to re-run: every statement is idempotent.
BEGIN;

-- One row per accepted settlement file; it is also the reconciliation run.
CREATE TABLE IF NOT EXISTS settlement_files (
    id uuid PRIMARY KEY,
    biller_id uuid NOT NULL REFERENCES billers(id),
    business_date date NOT NULL,
    file_sha256 char(64) NOT NULL,
    status varchar(16) NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING','COMPLETED','FAILED')),
    record_count integer NOT NULL CHECK (record_count > 0),
    matched_count integer NULL,
    submitted_by uuid NOT NULL REFERENCES users(id),
    last_error varchar(500) NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    -- The same content cannot be processed twice for one biller.
    CONSTRAINT uq_settlement_files_content UNIQUE (biller_id, file_sha256)
);

CREATE TABLE IF NOT EXISTS settlement_records (
    id uuid PRIMARY KEY,
    settlement_file_id uuid NOT NULL REFERENCES settlement_files(id),
    line_number integer NOT NULL,
    payment_reference varchar(40) NOT NULL,
    amount numeric(19,2) NOT NULL CHECK (amount > 0),
    status varchar(8) NOT NULL CHECK (status IN ('SETTLED','FAILED')),
    CONSTRAINT uq_settlement_records_reference UNIQUE (settlement_file_id, payment_reference)
);

CREATE TABLE IF NOT EXISTS reconciliation_items (
    id uuid PRIMARY KEY,
    settlement_file_id uuid NOT NULL REFERENCES settlement_files(id),
    payment_id uuid NULL REFERENCES payments(id),
    payment_reference varchar(40) NOT NULL,
    difference_type varchar(24) NOT NULL CHECK (difference_type IN
        ('SETTLED_BUT_FAILED','UNKNOWN_TO_PAYLINK','MISSING_FROM_FILE','AMOUNT_MISMATCH','STATUS_MISMATCH')),
    file_amount numeric(19,2) NULL,
    paylink_amount numeric(19,2) NULL,
    file_status varchar(8) NULL,
    paylink_status varchar(16) NULL,
    review_status varchar(8) NOT NULL DEFAULT 'OPEN' CHECK (review_status IN ('OPEN','REVIEWED')),
    created_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_reconciliation_items UNIQUE (settlement_file_id, payment_reference, difference_type)
);

-- Events written in the same transaction as the business change, published to RabbitMQ afterwards.
CREATE TABLE IF NOT EXISTS outbox_messages (
    id uuid PRIMARY KEY,
    type varchar(60) NOT NULL,
    payload jsonb NOT NULL,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    published_at timestamptz NULL
);
CREATE INDEX IF NOT EXISTS ix_outbox_unpublished ON outbox_messages(created_at) WHERE published_at IS NULL;

-- Messages a consumer has finished, recorded in the same transaction as its work.
CREATE TABLE IF NOT EXISTS processed_messages (
    consumer varchar(40) NOT NULL,
    message_id uuid NOT NULL,
    processed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (consumer, message_id)
);

COMMIT;
