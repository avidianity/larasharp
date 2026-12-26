-- The extended statistics. The print happens after all of them are dropped, which makes room for the same name.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    format('pg_statistic_ext %s', statistics.oid),
    format('definition of statistics %s.%I', statistics.stxnamespace::regnamespace, statistics.stxname),
    '',
    pg_get_statisticsobjdef(statistics.oid),
    '',
    format('select pg_get_statisticsobjdef(oid) from pg_statistic_ext where stxnamespace = %s and stxname = %L', statistics.stxnamespace::oid, statistics.stxname)
from pg_statistic_ext as statistics
where statistics.oid >= 16384
