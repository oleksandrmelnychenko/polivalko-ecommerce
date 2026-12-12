-- Least-privilege PostgreSQL role template for PoliValko (SEC-06).
-- Run once as cluster admin/owner after initial EF migrations, replacing the placeholder passwords,
-- then set POSTGRES_APP_USER / POSTGRES_APP_PASSWORD and POSTGRES_BACKUP_USER / POSTGRES_BACKUP_PASSWORD.
-- Works on both self-hosted PostgreSQL 18 and Neon (adapt schema list if new schemas are added).

DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'polivalko_app') THEN
    CREATE ROLE polivalko_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT PASSWORD 'CHANGE_ME_APP_PASSWORD';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'polivalko_backup') THEN
    CREATE ROLE polivalko_backup LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD 'CHANGE_ME_BACKUP_PASSWORD';
  END IF;
END
$$;

GRANT CONNECT ON DATABASE polivalko TO polivalko_app, polivalko_backup;
GRANT pg_read_all_data TO polivalko_backup;

-- Grant runtime DML only (no DDL/SUPERUSER) across application schemas.
DO $$
DECLARE
  s text;
BEGIN
  FOREACH s IN ARRAY ARRAY['public', 'accounting', 'catalog', 'content', 'customers', 'delivery', 'fiscal', 'identity', 'integration', 'notifications', 'ordering', 'payments', 'price_benchmarks']
  LOOP
    IF EXISTS (SELECT 1 FROM information_schema.schemata WHERE schema_name = s) THEN
      EXECUTE format('GRANT USAGE ON SCHEMA %I TO polivalko_app', s);
      EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %I TO polivalko_app', s);
      EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA %I TO polivalko_app', s);
      EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO polivalko_app', s);
      EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT USAGE, SELECT ON SEQUENCES TO polivalko_app', s);
    END IF;
  END LOOP;
END
$$;
