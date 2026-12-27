with stamp as materialized (select floor(extract(epoch from clock_timestamp()) * 1000)::bigint as ms limit 1)
select value, expires - s.ms
from framework.cache_entries as e join stamp as s on e.expires > s.ms
where e.scope = @scope and e.key = @key;
