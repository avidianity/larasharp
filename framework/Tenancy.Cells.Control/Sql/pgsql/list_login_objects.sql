-- The name is null when somebody removes the object at the same moment.
select objects.name
from (
    select
        case uses.deptype when 'o' then '' else 'rights on ' end
        || pg_describe_object(uses.classid, uses.objid, uses.objsubid)
        || format(' in database ''%s''', current_database()) as name
    from pg_shdepend as uses
    inner join pg_roles as logins on uses.refobjid = logins.oid
    where
        uses.refclassid = 'pg_authid'::regclass and logins.rolname = @login
        and uses.dbid in (0, (select databases.oid from pg_database as databases where databases.datname = current_database()))
) as objects
where objects.name is not null
order by objects.name
limit 10
