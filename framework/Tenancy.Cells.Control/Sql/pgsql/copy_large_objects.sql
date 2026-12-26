-- codeint-ignore-file select-without-filter-or-limit -- The check must read every large object.
-- codeint-ignore-file count-without-filter -- The check must read every large object.
-- codeint-ignore-file subquery-refers-to-outer-table -- Each object is read in parts, so no part is larger than 1 MB.
-- Reads each large object in parts of 1 MB, because it can be larger than one value.
-- It closes each one, because PostgreSQL searches all open objects for each new one.
select
    count(*)::text,
    sum(parts.total)::text,
    sum(parts.total * (objects.oid::bigint % 1000003 + 1))::text,
    sum(closed.answer)::text
from (select metadata.oid, lo_open(metadata.oid, 262144) as number from pg_largeobject_metadata as metadata) as objects
cross join lateral (select lo_lseek64(objects.number, 0, 2) as size) as sizes
cross join lateral (select case when sizes.size >= 0 then lo_close(objects.number) end as answer) as closed
cross join lateral (
    select coalesce(sum(
        ('x' || left(encode(sha256(convert_to(chunks.number || ':', 'UTF8') || lo_get(objects.oid, chunks.number * 1048576, 1048576)), 'hex'), 16))::bit(64)::bigint
    ), 0) as total
    from generate_series(0, sizes.size / 1048576) as chunks (number)
) as parts
