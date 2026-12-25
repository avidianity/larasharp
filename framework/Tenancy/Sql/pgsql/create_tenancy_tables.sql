-- +migrate Up
create schema if not exists framework;

create table framework.tenants (
    id uuid primary key,
    code text not null unique,
    name text not null,
    time_zone text not null,
    status text not null check (status in ('provisioning', 'active', 'paused', 'closed')),
    database_name text not null unique,
    created_at timestamptz not null,
    updated_at timestamptz not null
);

create table framework.tenant_hostnames (
    hostname text primary key,
    tenant_id uuid not null references framework.tenants (id) on delete cascade,
    created_at timestamptz not null
);
create index tenant_hostnames_tenant_id on framework.tenant_hostnames (tenant_id);

create table framework.tenant_keys (
    key text primary key,
    tenant_id uuid not null references framework.tenants (id) on delete cascade,
    purpose text not null check (purpose in ('webhook', 'websocket')),
    created_at timestamptz not null,
    expires_at timestamptz
);
create index tenant_keys_tenant_id on framework.tenant_keys (tenant_id);
create unique index tenant_keys_current on framework.tenant_keys (tenant_id, purpose) where expires_at is null;

-- +migrate Down
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.tenant_keys;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.tenant_hostnames;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.tenants;
