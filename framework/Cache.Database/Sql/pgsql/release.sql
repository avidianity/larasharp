with locked as materialized (
    select 1 from framework.cache_entries where scope = @scope and key = @key for update
), stamp as materialized (
    select floor(extract(epoch from clock_timestamp()) * 1000)::bigint as ms from locked limit 1
)
-- codeint-ignore-next-line table-read-twice -- Lock the row before sampling the clock for the delete.
delete from framework.cache_entries using stamp
where scope = @scope and key = @key and expires > stamp.ms and value = @expected
returning value, expires - stamp.ms;
