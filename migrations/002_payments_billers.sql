-- Safe to run repeatedly: the compose "migrate" service applies every file on each start.
BEGIN;

ALTER TABLE users ADD COLUMN IF NOT EXISTS velocity_blocked_until timestamptz NULL;

-- PayLink's own wallet (no user) receives fee income and pays commission.
CREATE UNIQUE INDEX IF NOT EXISTS ux_wallets_system ON wallets ((user_id IS NULL)) WHERE user_id IS NULL;
INSERT INTO wallets (id, user_id, currency)
VALUES ('00000000-0000-0000-0000-000000000001', NULL, 'EGP') ON CONFLICT DO NOTHING;

CREATE TABLE IF NOT EXISTS billers (
    id uuid PRIMARY KEY,
    code varchar(32) NOT NULL UNIQUE,
    name varchar(160) NOT NULL,
    adapter_key varchar(64) NOT NULL,
    status varchar(16) NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE','DISABLED'))
);

CREATE TABLE IF NOT EXISTS biller_services (
    id uuid PRIMARY KEY,
    biller_id uuid NOT NULL REFERENCES billers(id),
    name varchar(160) NOT NULL,
    category varchar(16) NOT NULL CHECK (category IN ('ELECTRICITY','WATER','MOBILE','INTERNET')),
    min_amount numeric(19,2) NOT NULL,
    max_amount numeric(19,2) NOT NULL CHECK (max_amount >= min_amount),
    status varchar(16) NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE','DISABLED'))
);

CREATE TABLE IF NOT EXISTS service_fields (
    service_id uuid NOT NULL REFERENCES biller_services(id),
    name varchar(64) NOT NULL,
    label varchar(160) NOT NULL,
    required boolean NOT NULL DEFAULT true,
    PRIMARY KEY (service_id, name)
);

CREATE TABLE IF NOT EXISTS payments (
    id uuid PRIMARY KEY,
    reference varchar(40) NOT NULL UNIQUE,
    customer_id uuid NOT NULL REFERENCES users(id),
    agent_id uuid NULL REFERENCES users(id),
    service_id uuid NOT NULL REFERENCES biller_services(id),
    inputs jsonb NOT NULL,
    amount numeric(19,2) NOT NULL CHECK (amount > 0),
    fee_amount numeric(19,2) NOT NULL CHECK (fee_amount >= 0),
    total_amount numeric(19,2) NOT NULL CHECK (total_amount = amount + fee_amount),
    status varchar(20) NOT NULL CHECK (status IN
        ('INITIATED','FUNDS_HELD','SENT_TO_BILLER','COMPLETED','FAILED','UNKNOWN','REJECTED','REFUNDED')),
    failure_reason varchar(240) NULL,
    retry_count int NOT NULL DEFAULT 0 CHECK (retry_count BETWEEN 0 AND 3),
    next_retry_at timestamptz NULL,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_payments_customer_created ON payments(customer_id, created_at DESC);

CREATE TABLE IF NOT EXISTS payment_transitions (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    payment_id uuid NOT NULL REFERENCES payments(id),
    from_status varchar(20) NOT NULL,
    to_status varchar(20) NOT NULL,
    cause varchar(240) NOT NULL,
    occurred_at timestamptz NOT NULL
);

CREATE TABLE IF NOT EXISTS idempotency_records (
    requester_id uuid NOT NULL REFERENCES users(id),
    idempotency_key varchar(128) NOT NULL,
    request_hash char(64) NOT NULL,
    payment_id uuid NOT NULL UNIQUE REFERENCES payments(id),
    PRIMARY KEY (requester_id, idempotency_key)
);

CREATE TABLE IF NOT EXISTS holds (
    payment_id uuid PRIMARY KEY REFERENCES payments(id),
    wallet_id uuid NOT NULL REFERENCES wallets(id),
    amount numeric(19,2) NOT NULL CHECK (amount > 0),
    status varchar(16) NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE','RELEASED','CAPTURED'))
);

-- Reserved for runtime-editable fees (FR-24). Fee values are read from configuration for now.
CREATE TABLE IF NOT EXISTS fee_rules (
    category varchar(16) PRIMARY KEY,
    strategy varchar(16) NOT NULL CHECK (strategy IN ('FIXED','PERCENTAGE','TIERED')),
    parameters jsonb NOT NULL
);

CREATE TABLE IF NOT EXISTS notifications (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users(id),
    payment_id uuid NULL REFERENCES payments(id),
    channel varchar(8) NOT NULL CHECK (channel IN ('SMS','EMAIL','PUSH')),
    template_code varchar(64) NOT NULL,
    status varchar(16) NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING','SENT','UNDELIVERED')),
    attempt_count int NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS commissions (
    payment_id uuid PRIMARY KEY REFERENCES payments(id),
    agent_id uuid NOT NULL REFERENCES users(id),
    rate numeric(5,4) NOT NULL,
    amount numeric(19,2) NOT NULL CHECK (amount >= 0)
);

-- Demo catalog. Fixed ids so requests and tests can refer to them.
INSERT INTO billers (id, code, name, adapter_key) VALUES
    ('10000000-0000-0000-0000-000000000001','ELECTROCO','ElectroCo','electroco'),
    ('10000000-0000-0000-0000-000000000002','AQUACO','AquaCo','aquaco'),
    ('10000000-0000-0000-0000-000000000003','TOPUPNET','TopUpNet','topupnet')
ON CONFLICT DO NOTHING;
INSERT INTO biller_services (id, biller_id, name, category, min_amount, max_amount) VALUES
    ('20000000-0000-0000-0000-000000000001','10000000-0000-0000-0000-000000000001','Electricity bill','ELECTRICITY',5,10000),
    ('20000000-0000-0000-0000-000000000002','10000000-0000-0000-0000-000000000002','Water bill','WATER',5,10000),
    ('20000000-0000-0000-0000-000000000003','10000000-0000-0000-0000-000000000003','Mobile top-up','MOBILE',5,10000)
ON CONFLICT DO NOTHING;
INSERT INTO service_fields (service_id, name, label) VALUES
    ('20000000-0000-0000-0000-000000000001','meterNumber','Meter number'),
    ('20000000-0000-0000-0000-000000000002','meterNumber','Meter number'),
    ('20000000-0000-0000-0000-000000000003','phoneNumber','Phone number')
ON CONFLICT DO NOTHING;

COMMIT;
