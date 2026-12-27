-- +migrate Up
create table framework.cells (
    id uuid primary key,
    name text not null unique check (name ~ '^[a-z][a-z0-9-]{1,30}$'),
    version_line text not null check (version_line ~ '^[0-9]+\.[0-9]+$'),
    version text,
    api_url text,
    database_server text,
    database_login text,
    description jsonb,
    status text not null check (status in ('creating', 'active', 'draining', 'retired')),
    created_at timestamptz not null default now(),
    updated_at timestamptz not null default now(),
    constraint cells_serving_is_complete check (
        status not in ('active', 'draining') or (version is not null and api_url is not null and database_login is not null)
    )
);

create table framework.operations (
    id uuid primary key,
    action text not null check (
        action in ('cell.create', 'cell.switch', 'cell.drain', 'cell.retire', 'tenant.create', 'tenant.move', 'tenant.drop-copy')
    ),
    input jsonb not null,
    status text not null default 'pending' check (status in ('pending', 'running', 'done', 'failed', 'cancelled', 'broken')),
    step text,
    requested_by text not null,
    error text,
    created_at timestamptz not null default now(),
    started_at timestamptz,
    cancel_requested_at timestamptz,
    finished_at timestamptz
);
create index operations_pending on framework.operations (id) where status = 'pending';

create table framework.tenant_moves (
    id uuid primary key,
    tenant_id uuid not null references framework.tenants (id),
    source_cell_id uuid not null references framework.cells (id),
    target_cell_id uuid not null references framework.cells (id),
    operation_id uuid not null references framework.operations (id),
    source_database text not null,
    target_database text not null,
    source_server text,
    target_server text,
    state text not null check (state in ('closing', 'copying', 'switched', 'done', 'reverted')),
    is_back boolean not null default false,
    requested_by text not null,
    error text,
    created_at timestamptz not null default now(),
    closed_at timestamptz,
    switched_at timestamptz,
    finished_at timestamptz,
    constraint tenant_moves_changes_the_cell check (source_cell_id <> target_cell_id),
    constraint tenant_moves_changes_the_database check (
        source_database <> target_database or lower(source_server) is distinct from lower(target_server)
    ),
    constraint tenant_moves_switch_has_a_time check (state not in ('switched', 'done') or switched_at is not null)
);
create index tenant_moves_target_cell_id on framework.tenant_moves (target_cell_id);
create unique index tenant_moves_one_of_an_operation on framework.tenant_moves (operation_id) where state <> 'reverted';
create unique index tenant_moves_one_open on framework.tenant_moves (tenant_id) where state in ('closing', 'copying', 'switched');

alter table framework.tenants add column cell_id uuid references framework.cells (id);
alter table framework.tenants add column move_id uuid references framework.tenant_moves (id);
create index tenants_cell_id on framework.tenants (cell_id);

create table framework.cell_instances (
    id uuid primary key,
    cell_id uuid references framework.cells (id),
    role text not null check (role in ('router', 'serve', 'queue', 'schedule', 'command')),
    host text not null,
    version text not null,
    seen_revision uuid,
    busy uuid[] not null default '{}',
    state text not null check (state in ('running', 'stopping')),
    started_at timestamptz not null default now(),
    heartbeat_at timestamptz not null default now(),
    constraint cell_instances_only_routers_have_no_cell check ((cell_id is null) = (role = 'router'))
);
create index cell_instances_cell_id on framework.cell_instances (cell_id);

create table framework.cell_routing (
    id boolean primary key default true check (id),
    revision uuid not null default gen_random_uuid()
);
insert into framework.cell_routing default values;

create table framework.tenant_missed_tasks (
    tenant_id uuid not null references framework.tenants (id) on delete cascade,
    task text not null,
    due_at timestamptz not null,
    primary key (tenant_id, task)
);

create table framework.revoked_tokens (
    token_id text primary key,
    expires_at timestamptz not null
);
create index revoked_tokens_expires_at on framework.revoked_tokens (expires_at);

-- +migrate Down
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.tenant_missed_tasks;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.revoked_tokens;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.cell_routing;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.cell_instances;
alter table framework.tenants drop column if exists move_id;
alter table framework.tenants drop column if exists cell_id;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.tenant_moves;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.operations;
-- codeint-ignore-next-line drop -- Rolling back removes only a table this migration added.
drop table if exists framework.cells;
