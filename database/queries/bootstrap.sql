create table if not exists public.migrations (
    name text primary key,
    checksum text not null,
    batch integer not null check (batch > 0),
    applied_at timestamptz not null default clock_timestamp()
);
