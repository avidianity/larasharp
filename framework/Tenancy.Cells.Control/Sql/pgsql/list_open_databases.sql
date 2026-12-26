select datname::text
from pg_database
where datname = any(@names) and datallowconn and datconnlimit <> -2
order by datname
