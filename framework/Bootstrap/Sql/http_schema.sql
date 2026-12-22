SELECT pg_advisory_xact_lock(792640033);
CREATE SCHEMA IF NOT EXISTS framework;
CREATE UNLOGGED TABLE IF NOT EXISTS framework.cache_entries (
    scope text NOT NULL,
    key text NOT NULL,
    value text NOT NULL,
    expires bigint NOT NULL,
    PRIMARY KEY (scope, key)
);
CREATE INDEX IF NOT EXISTS cache_entries_expiry ON framework.cache_entries (expires);
