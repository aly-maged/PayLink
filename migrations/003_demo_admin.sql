-- Local demo admin so the catalog endpoints can be tried. Remove once real login exists.
INSERT INTO users (id, role, phone_number, full_name)
VALUES ('30000000-0000-0000-0000-000000000001', 'ADMIN', '+200000000000', 'Demo Admin')
ON CONFLICT DO NOTHING;
