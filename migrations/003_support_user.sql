-- Migration 003: a seed support user for the support endpoints until real authentication exists. Safe to re-run.
INSERT INTO users (id, role, phone_number, full_name, verification_level)
VALUES ('00000000-0000-0000-0000-0000000000a2', 'SUPPORT', 'seed-support', 'Seed Support', 'VERIFIED')
ON CONFLICT DO NOTHING;
