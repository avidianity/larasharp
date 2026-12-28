select case
    when to_regclass(name) is null then name || ' is missing. Run ''dotnet run --project app -- migrations:publish'' and ''dotnet run --project app -- migrate''.'
    when not (has_table_privilege(name, 'SELECT') and has_table_privilege(name, 'INSERT')
        and has_table_privilege(name, 'UPDATE') and has_table_privilege(name, 'DELETE'))
        then name || ' requires SELECT, INSERT, UPDATE and DELETE permissions.'
end
from (values (1, 'framework.cache_entries'), (2, 'framework.cache_locks')) as tables(position, name)
order by position
limit 2;
