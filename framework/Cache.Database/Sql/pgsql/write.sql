with locked as materialized (
    select expires from framework.cache_entries where scope = @scope and key = @key for update
), stamp as materialized (
    select max(expires) is not null as present, floor(extract(epoch from clock_timestamp()) * 1000)::bigint as ms from locked limit 1
)
insert into framework.cache_entries as old (scope, key, value, expires)
select @scope, @key, @value, ms + @ttl from stamp limit 1
on conflict (scope, key) do update set
    value = excluded.value, expires = excluded.expires
where (select present from stamp limit 1)
    and (@verb = 'Put' or old.expires <= excluded.expires - @ttl)
returning value, expires - case when (select present from stamp limit 1)
    then (select ms from stamp limit 1)
    else floor(extract(epoch from clock_timestamp()) * 1000)::bigint end;
