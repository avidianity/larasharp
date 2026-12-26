select datname
from pg_database
where
    datname <> current_database()
    and oid in (
        select uses.dbid
        from pg_shdepend as uses
        inner join pg_roles as logins on uses.refobjid = logins.oid
        where uses.refclassid = 'pg_authid'::regclass and logins.rolname = @login
    )
order by datname
