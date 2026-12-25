select format('The control login may not give rights on table framework.%s. Run the central migrations with this login, or make it a member of %I.', pg_class.relname, pg_get_userbyid(pg_class.relowner)) as problem
from pg_class
where
    pg_class.relnamespace = to_regnamespace('framework') and pg_class.relkind in ('r', 'p')
    -- codeint-ignore-next-line function-on-filter-column -- The catalog has few of these rows, and only this function follows memberships.
    and not pg_has_role(pg_class.relowner, 'usage')
union all
select format('The control login may not give rights on schema framework, which belongs to %I.', pg_get_userbyid(pg_namespace.nspowner))
from pg_namespace
where
    pg_namespace.nspname = 'framework'
    -- codeint-ignore-next-line function-on-filter-column -- The catalog has few of these rows, and only this function follows memberships.
    and not pg_has_role(pg_namespace.nspowner, 'usage')
union all
select format('Not every login may connect to the central database, and it belongs to %I, so the control login cannot allow it.', pg_get_userbyid(pg_database.datdba))
from pg_database
where
    pg_database.datname = current_database()
    -- codeint-ignore-next-line function-on-filter-column -- The catalog has few of these rows, and only this function follows memberships.
    and not has_database_privilege('public', pg_database.oid, 'connect')
    -- codeint-ignore-next-line function-on-filter-column -- The catalog has few of these rows, and only this function follows memberships.
    and not pg_has_role(pg_database.datdba, 'usage')
