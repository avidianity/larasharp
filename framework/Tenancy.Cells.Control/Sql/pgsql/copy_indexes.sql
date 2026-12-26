-- Other lists have the method, the options, the columns and the expressions of an index.
select
    format('pg_class %s', indexes.indrelid),
    'definition of index',
    indexes.indexrelid::regclass::text,
    concat_ws(
        ' ', indexes.indnatts, indexes.indnkeyatts, indexes.indisunique, indexes.indnullsnotdistinct, indexes.indisprimary, indexes.indisexclusion,
        indexes.indimmediate, indexes.indisvalid, indexes.indisclustered, indexes.indisreplident
    )
from pg_index as indexes
inner join pg_class as tables on tables.oid = indexes.indrelid
where indexes.indexrelid >= 16384 and tables.relnamespace <> 'pg_toast'::regnamespace
