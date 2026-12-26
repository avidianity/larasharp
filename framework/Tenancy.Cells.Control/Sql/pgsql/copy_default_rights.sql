-- codeint-ignore-file select-without-filter-or-limit -- The list has the five kinds of default privileges.
-- The rights that later objects of a login get in every schema. With @is_first, they are the ones of a new login.
select '', 'default ' || kinds.name, '', '', @login, coalesce(defaults.defaclacl, acldefault(kinds.code::"char", owners.oid))::text
from (values ('r', 'r', 'tables'), ('s', 'S', 'sequences'), ('f', 'f', 'routines'), ('T', 'T', 'types'), ('n', 'n', 'schemas')) as kinds (code, stored, name)
inner join pg_roles as owners on owners.rolname = @login
left join pg_default_acl as defaults
    on defaults.defaclrole = owners.oid and defaults.defaclnamespace = 0 and defaults.defaclobjtype = kinds.stored::"char"
        and not cast(@is_first as boolean)
