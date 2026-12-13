BEGIN;

CREATE TABLE IF NOT EXISTS users (
    id uuid PRIMARY KEY,
    role varchar(16) NOT NULL CHECK (role IN ('CUSTOMER','AGENT','SUPPORT','ADMIN')),
    phone_number varchar(32) NOT NULL UNIQUE,
    full_name varchar(160) NOT NULL,
    verification_level varchar(16) NOT NULL DEFAULT 'BASIC' CHECK (verification_level IN ('BASIC','VERIFIED')),
    blocked_until timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS wallets (
    id uuid PRIMARY KEY,
    user_id uuid UNIQUE NULL REFERENCES users(id),
    currency char(3) NOT NULL DEFAULT 'EGP' CHECK (currency = 'EGP'),
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS ledger_entries (
    id uuid PRIMARY KEY,
    wallet_id uuid NOT NULL REFERENCES wallets(id),
    payment_id uuid NULL,
    type varchar(20) NOT NULL CHECK (type IN ('TOP_UP','HOLD','RELEASE','CAPTURE','COMMISSION','REFUND')),
    bucket varchar(16) NOT NULL CHECK (bucket IN ('AVAILABLE','HELD')),
    amount numeric(19,2) NOT NULL CHECK (amount <> 0),
    reason varchar(240) NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    actor_user_id uuid NULL REFERENCES users(id)
);
CREATE INDEX IF NOT EXISTS ix_ledger_entries_wallet_created ON ledger_entries(wallet_id, created_at DESC);
CREATE INDEX IF NOT EXISTS ix_ledger_entries_payment ON ledger_entries(payment_id) WHERE payment_id IS NOT NULL;

CREATE TABLE IF NOT EXISTS audit_logs (
    id uuid PRIMARY KEY,
    who varchar(160) NOT NULL,
    "when" timestamptz NOT NULL DEFAULT now(),
    why varchar(240) NOT NULL,
    action varchar(80) NOT NULL,
    entity_type varchar(80) NOT NULL,
    entity_id uuid NOT NULL,
    ledger_entry_id uuid NULL REFERENCES ledger_entries(id)
);
CREATE INDEX IF NOT EXISTS ix_audit_logs_entity ON audit_logs(entity_type, entity_id, "when" DESC);

-- Ledger and audit history are append-only for the application role.
COMMIT;
