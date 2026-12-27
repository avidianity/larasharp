create table if not exists cache_entries (
    scope text not null,
    key text not null,
    value text not null,
    expires bigint not null,
    primary key (scope, key)
);
create index if not exists cache_entries_expiry on cache_entries (expires);
create table if not exists cache_locks (
    scope text not null,
    key text not null,
    value text not null,
    expires bigint not null,
    primary key (scope, key)
);
create index if not exists cache_locks_expiry on cache_locks (expires);
select null;
