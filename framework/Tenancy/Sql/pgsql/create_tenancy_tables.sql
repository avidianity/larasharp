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

-- +migrate Down
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.tenant_hostnames;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.tenants;
