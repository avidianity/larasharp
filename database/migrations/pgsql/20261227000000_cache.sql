-- +migrate Up
create schema if not exists framework;
create unlogged table if not exists framework.cache_entries (
    scope text not null,
    key text not null,
    value text not null,
    expires bigint not null,
    primary key (scope, key)
);
create index if not exists cache_entries_expiry on framework.cache_entries (expires);
create table if not exists framework.cache_locks (
    scope text not null,
    key text not null,
    value text not null,
    expires bigint not null,
    primary key (scope, key)
);
create index if not exists cache_locks_expiry on framework.cache_locks (expires);

-- +migrate Down
-- Older releases use the same tables. Keep their live locks and values on rollback.
select 1;
