-- +migrate Up
create table tenants (
    id text primary key,
    code text not null unique,
    name text not null,
    time_zone text not null,
    status text not null check (status in ('provisioning', 'active', 'paused', 'closed')),
    database_name text not null unique,
    created_at text not null,
    updated_at text not null
);

create table tenant_hostnames (
    hostname text primary key,
    tenant_id text not null references tenants (id) on delete cascade,
    created_at text not null
);
create index tenant_hostnames_tenant_id on tenant_hostnames (tenant_id);

create table tenant_keys (
    key text primary key,
    tenant_id text not null references tenants (id) on delete cascade,
    purpose text not null check (purpose in ('webhook', 'websocket')),
    created_at text not null,
    expires_at text
);
create index tenant_keys_tenant_id on tenant_keys (tenant_id);
create unique index tenant_keys_current on tenant_keys (tenant_id, purpose) where expires_at is null;

-- +migrate Down
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists tenant_keys;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists tenant_hostnames;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists tenants;
