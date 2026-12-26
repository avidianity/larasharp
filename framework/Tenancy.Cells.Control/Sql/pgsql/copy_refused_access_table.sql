-- What makes a table that decides about access run code of the tenant when the control login reads it or writes to it.
-- The other files 'copy_refused_access_*' look at its parts.
select case when tables.relkind <> 'r' then 'is not a normal table' else 'has row level security' end
from pg_class as tables
where tables.oid = cast(@table as regclass) and (tables.relkind <> 'r' or tables.relrowsecurity)
