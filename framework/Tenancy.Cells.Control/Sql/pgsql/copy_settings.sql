-- codeint-ignore-file tables-without-join-condition -- The function gives the entries of one row.
select
    coalesce(case when roles.rolname = @login then 'cell' else roles.rolname end, ''),
    split_part(entries.entry, '=', 1),
    substr(entries.entry, strpos(entries.entry, '=') + 1)
from pg_db_role_setting as settings
inner join pg_database as databases on databases.oid = settings.setdatabase
left join pg_roles as roles on roles.oid = settings.setrole
cross join unnest(settings.setconfig) as entries (entry)
where databases.datname = @name
order by roles.rolname, split_part(entries.entry, '=', 1)
