select
    own.oid::bigint,
    space.nspname::text,
    own.collname::text,
    pg_collation_is_visible(own.oid),
    own.collisdeterministic
from pg_collation own
join pg_namespace space on space.oid = own.collnamespace
where own.collencoding in (-1, (select base.encoding from pg_database base where base.datname = current_database()))
