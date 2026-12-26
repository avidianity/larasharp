-- A connection limit of -2 marks a database whose removal was interrupted. PostgreSQL then only accepts another removal.
select datallowconn, datconnlimit = -2
from pg_database
where datname = @name
