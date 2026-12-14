-- Migration 002: biller catalog, payments, idempotency, holds, fees, limits, commissions, notifications, refunds.
-- Adds 12 tables (16 in total with migration 001). Safe to re-run: every statement is idempotent.
-- Money columns are numeric(19,2); no floating point anywhere.
BEGIN;

-- Exactly one PayLink (system) wallet may exist: the wallet with no owner (brief 2.2 step 7, fee income).
CREATE UNIQUE INDEX IF NOT EXISTS ux_wallets_single_system ON wallets ((true)) WHERE user_id IS NULL;

CREATE TABLE IF NOT EXISTS billers (
    id uuid PRIMARY KEY,
    code varchar(32) NOT NULL UNIQUE,
    name varchar(120) NOT NULL,
    adapter_key varchar(40) NOT NULL,
    status varchar(16) NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE','DISABLED')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS biller_services (
    id uuid PRIMARY KEY,
    biller_id uuid NOT NULL REFERENCES billers(id),
    code varchar(40) NOT NULL,
    name varchar(120) NOT NULL,
    -- [{"name":"meter_number","label":"Meter number","type":"string","required":true,"pattern":"^[0-9]{6,12}$"}]
    input_fields jsonb NOT NULL DEFAULT '[]'::jsonb CHECK (jsonb_typeof(input_fields) = 'array'),
    min_amount numeric(19,2) NOT NULL CHECK (min_amount > 0),
    max_amount numeric(19,2) NOT NULL,
    status varchar(16) NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE','DISABLED')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_biller_services_code UNIQUE (biller_id, code),
    CONSTRAINT ck_biller_services_range CHECK (max_amount >= min_amount)
);

CREATE TABLE IF NOT EXISTS payments (
    id uuid PRIMARY KEY,
    reference varchar(40) NOT NULL UNIQUE,
    customer_id uuid NOT NULL REFERENCES users(id),
    agent_id uuid NULL REFERENCES users(id),
    service_id uuid NOT NULL REFERENCES biller_services(id),
    customer_inputs jsonb NOT NULL DEFAULT '{}'::jsonb,
    amount numeric(19,2) NOT NULL CHECK (amount > 0),
    fee_amount numeric(19,2) NOT NULL CHECK (fee_amount >= 0),
    total_amount numeric(19,2) NOT NULL,
    status varchar(16) NOT NULL DEFAULT 'INITIATED'
        CHECK (status IN ('INITIATED','FUNDS_HELD','SENT_TO_BILLER','COMPLETED','REJECTED','FAILED','UNKNOWN','REFUNDED')),
    failure_reason varchar(240) NULL,
    retry_count smallint NOT NULL DEFAULT 0 CHECK (retry_count BETWEEN 0 AND 3),
    next_retry_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_payments_total CHECK (total_amount = amount + fee_amount)
);
CREATE INDEX IF NOT EXISTS ix_payments_customer_created ON payments(customer_id, created_at DESC);
CREATE INDEX IF NOT EXISTS ix_payments_status_retry ON payments(status, next_retry_at) WHERE status = 'UNKNOWN';

-- Payment reference on ledger entries now points at a real payment (column existed since 001).
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fk_ledger_entries_payment') THEN
        ALTER TABLE ledger_entries
            ADD CONSTRAINT fk_ledger_entries_payment FOREIGN KEY (payment_id) REFERENCES payments(id);
    END IF;
END $$;

CREATE TABLE IF NOT EXISTS holds (
    id uuid PRIMARY KEY,
    wallet_id uuid NOT NULL REFERENCES wallets(id),
    payment_id uuid NOT NULL UNIQUE REFERENCES payments(id),
    amount numeric(19,2) NOT NULL CHECK (amount > 0),
    status varchar(16) NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE','RELEASED','CAPTURED')),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS idempotency_records (
    id uuid PRIMARY KEY,
    requester_id uuid NOT NULL REFERENCES users(id),
    idempotency_key varchar(120) NOT NULL,
    request_hash char(64) NOT NULL,
    payment_id uuid NOT NULL UNIQUE REFERENCES payments(id),
    created_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_idempotency_requester_key UNIQUE (requester_id, idempotency_key)
);

-- Insert-only history of every transition (and every rejected illegal transition attempt).
CREATE TABLE IF NOT EXISTS payment_events (
    id uuid PRIMARY KEY,
    payment_id uuid NOT NULL REFERENCES payments(id),
    event_type varchar(60) NOT NULL,
    from_status varchar(16) NULL,
    to_status varchar(16) NULL,
    detail varchar(500) NULL,
    occurred_at timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_payment_events_payment ON payment_events(payment_id, occurred_at);

CREATE TABLE IF NOT EXISTS refunds (
    id uuid PRIMARY KEY,
    payment_id uuid NOT NULL REFERENCES payments(id),
    type varchar(20) NOT NULL CHECK (type IN ('FAILED_RELEASE','CUSTOMER_REQUEST')),
    status varchar(16) NOT NULL CHECK (status IN ('PENDING','APPROVED','DECLINED')),
    amount numeric(19,2) NOT NULL CHECK (amount > 0),
    decided_by uuid NULL REFERENCES users(id),
    created_at timestamptz NOT NULL DEFAULT now(),
    decided_at timestamptz NULL
);
-- A payment can be refunded at most once (declined requests do not count).
CREATE UNIQUE INDEX IF NOT EXISTS ux_refunds_one_active_per_payment ON refunds(payment_id) WHERE status <> 'DECLINED';

CREATE TABLE IF NOT EXISTS fee_rules (
    id uuid PRIMARY KEY,
    service_id uuid NOT NULL UNIQUE REFERENCES biller_services(id),
    strategy varchar(16) NOT NULL CHECK (strategy IN ('FIXED','PERCENTAGE','TIERED')),
    fixed_fee numeric(19,2) NULL CHECK (fixed_fee >= 0),
    percentage numeric(7,4) NULL CHECK (percentage >= 0),
    minimum_fee numeric(19,2) NULL CHECK (minimum_fee >= 0),
    tier_threshold numeric(19,2) NULL CHECK (tier_threshold > 0),
    tier_low_fee numeric(19,2) NULL CHECK (tier_low_fee >= 0),
    tier_high_fee numeric(19,2) NULL CHECK (tier_high_fee >= 0),
    updated_at timestamptz NOT NULL DEFAULT now(),
    -- Each strategy must carry the columns it needs.
    CONSTRAINT ck_fee_rules_shape CHECK (
        (strategy = 'FIXED' AND fixed_fee IS NOT NULL)
        OR (strategy = 'PERCENTAGE' AND percentage IS NOT NULL AND minimum_fee IS NOT NULL)
        OR (strategy = 'TIERED' AND tier_threshold IS NOT NULL AND tier_low_fee IS NOT NULL AND tier_high_fee IS NOT NULL))
);

-- During [start_date, end_date] the fee is 0 for this biller (brief 2.6).
CREATE TABLE IF NOT EXISTS fee_promotions (
    id uuid PRIMARY KEY,
    biller_id uuid NOT NULL REFERENCES billers(id),
    start_date date NOT NULL,
    end_date date NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_fee_promotions_range CHECK (end_date >= start_date)
);

-- Business-rule values live here (editable without redeploy, FR-24) instead of in code.
CREATE TABLE IF NOT EXISTS limit_settings (
    id uuid PRIMARY KEY,
    kind varchar(16) NOT NULL CHECK (kind IN ('DAILY','SINGLE_MIN','SINGLE_MAX')),
    verification_level varchar(16) NULL CHECK (verification_level IN ('BASIC','VERIFIED')),
    value numeric(19,2) NOT NULL CHECK (value > 0),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_limit_settings_level CHECK ((kind = 'DAILY') = (verification_level IS NOT NULL))
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_limit_settings_kind_level ON limit_settings(kind, COALESCE(verification_level, ''));

CREATE TABLE IF NOT EXISTS commissions (
    id uuid PRIMARY KEY,
    payment_id uuid NOT NULL UNIQUE REFERENCES payments(id),
    agent_id uuid NOT NULL REFERENCES users(id),
    rate numeric(5,4) NOT NULL CHECK (rate >= 0 AND rate <= 1),
    amount numeric(19,2) NOT NULL CHECK (amount >= 0),
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS notifications (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users(id),
    payment_id uuid NULL REFERENCES payments(id),
    channel varchar(8) NOT NULL CHECK (channel IN ('SMS','EMAIL','PUSH')),
    template_code varchar(60) NOT NULL,
    status varchar(16) NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING','SENT','UNDELIVERED')),
    attempt_count smallint NOT NULL DEFAULT 0 CHECK (attempt_count BETWEEN 0 AND 4),
    last_error varchar(240) NULL,
    next_attempt_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now()
);
-- One message per payment, channel and template: a replayed event cannot send the same SMS twice.
CREATE UNIQUE INDEX IF NOT EXISTS ux_notifications_dedupe ON notifications(payment_id, channel, template_code) WHERE payment_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_notifications_pending ON notifications(next_attempt_at) WHERE status = 'PENDING';

-- ---------------------------------------------------------------------------
-- Seed data (idempotent). Fixed ids so tests and docs can refer to them.
-- ---------------------------------------------------------------------------

-- PayLink system wallet (fee income) and a seed admin used by the admin catalog endpoints until real auth exists.
INSERT INTO users (id, role, phone_number, full_name, verification_level)
VALUES ('00000000-0000-0000-0000-0000000000a1', 'ADMIN', 'seed-admin', 'Seed Admin', 'VERIFIED')
ON CONFLICT DO NOTHING;
INSERT INTO wallets (id, user_id, currency)
SELECT '00000000-0000-0000-0000-0000000000b1', NULL, 'EGP'
WHERE NOT EXISTS (SELECT 1 FROM wallets WHERE user_id IS NULL);

-- Business-rule values from brief 2.6.
INSERT INTO limit_settings (id, kind, verification_level, value) VALUES
    ('00000000-0000-0000-0000-0000000000c1', 'DAILY', 'BASIC', 5000.00),
    ('00000000-0000-0000-0000-0000000000c2', 'DAILY', 'VERIFIED', 30000.00),
    ('00000000-0000-0000-0000-0000000000c3', 'SINGLE_MIN', NULL, 5.00),
    ('00000000-0000-0000-0000-0000000000c4', 'SINGLE_MAX', NULL, 10000.00)
ON CONFLICT DO NOTHING;

INSERT INTO billers (id, code, name, adapter_key, status) VALUES
    ('00000000-0000-0000-0001-000000000001', 'ELECTROCO', 'ElectroCo', 'electroco', 'ACTIVE'),
    ('00000000-0000-0000-0001-000000000002', 'AQUACO', 'AquaCo', 'aquaco', 'ACTIVE'),
    ('00000000-0000-0000-0001-000000000003', 'TOPUPNET', 'TopUpNet', 'topupnet', 'ACTIVE'),
    -- NetCo (daily batch) is optional in the brief: kept disabled until its adapter exists.
    ('00000000-0000-0000-0001-000000000004', 'NETCO', 'NetCo', 'netco', 'DISABLED')
ON CONFLICT DO NOTHING;

INSERT INTO biller_services (id, biller_id, code, name, input_fields, min_amount, max_amount) VALUES
    ('00000000-0000-0000-0002-000000000001', '00000000-0000-0000-0001-000000000001', 'ELECTRICITY_BILL', 'Electricity bill',
     '[{"name":"meter_number","label":"Meter number","type":"string","required":true,"pattern":"^[0-9]{6,12}$"}]', 5.00, 10000.00),
    ('00000000-0000-0000-0002-000000000002', '00000000-0000-0000-0001-000000000002', 'WATER_BILL', 'Water bill',
     '[{"name":"account_number","label":"Water account number","type":"string","required":true,"pattern":"^[0-9]{6,12}$"}]', 5.00, 10000.00),
    ('00000000-0000-0000-0002-000000000003', '00000000-0000-0000-0001-000000000003', 'MOBILE_TOPUP', 'Mobile top-up',
     '[{"name":"phone_number","label":"Phone number","type":"string","required":true,"pattern":"^01[0-9]{9}$"}]', 5.00, 10000.00),
    ('00000000-0000-0000-0002-000000000004', '00000000-0000-0000-0001-000000000004', 'INTERNET_BILL', 'Internet bill',
     '[{"name":"subscriber_id","label":"Subscriber ID","type":"string","required":true,"pattern":null}]', 5.00, 10000.00)
ON CONFLICT DO NOTHING;

-- Fee rules from brief 2.6: electricity and water fixed 2.50; top-up 1.5% (min 1 EGP); internet 2 EGP up to 200, else 4.
INSERT INTO fee_rules (id, service_id, strategy, fixed_fee, percentage, minimum_fee, tier_threshold, tier_low_fee, tier_high_fee) VALUES
    ('00000000-0000-0000-0003-000000000001', '00000000-0000-0000-0002-000000000001', 'FIXED', 2.50, NULL, NULL, NULL, NULL, NULL),
    ('00000000-0000-0000-0003-000000000002', '00000000-0000-0000-0002-000000000002', 'FIXED', 2.50, NULL, NULL, NULL, NULL, NULL),
    ('00000000-0000-0000-0003-000000000003', '00000000-0000-0000-0002-000000000003', 'PERCENTAGE', NULL, 0.0150, 1.00, NULL, NULL, NULL),
    ('00000000-0000-0000-0003-000000000004', '00000000-0000-0000-0002-000000000004', 'TIERED', NULL, NULL, NULL, 200.00, 2.00, 4.00)
ON CONFLICT DO NOTHING;

COMMIT;
