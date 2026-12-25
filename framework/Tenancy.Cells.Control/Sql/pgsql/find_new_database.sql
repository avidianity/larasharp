select datallowconn
from pg_database
where datname = @name
