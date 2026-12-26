-- Tells whether a login gets another search path than "$user", public in this database.
select coalesce(bool_or(starts_with(setting.entry, 'search_path=')), false)
from pg_db_role_setting as settings
left join pg_database as databases on databases.oid = settings.setdatabase
left join pg_roles as roles on roles.oid = settings.setrole
left join lateral unnest(settings.setconfig) as setting (entry) on true
where
    (settings.setdatabase = 0 or databases.datname = current_database())
    and (settings.setrole = 0 or roles.rolname = @login)
