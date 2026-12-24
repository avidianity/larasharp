create schema if not exists framework;

create table framework.tenant_owner (
    tenant_id uuid primary key,
    seeded_at timestamptz
);
