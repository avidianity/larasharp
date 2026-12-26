select classes.oid::regclass::text
from pg_class as classes
where classes.relkind = 'm' and classes.relispopulated
order by classes.oid::regclass::text
