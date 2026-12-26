-- The rights that later objects of a login get in one schema, in addition to the ones in every schema.
select '', 'default ' || kinds.name, defaults.defaclnamespace::regnamespace::text, '', @login, defaults.defaclacl::text
from pg_default_acl as defaults
inner join (values ('r', 'tables'), ('S', 'sequences'), ('f', 'routines'), ('T', 'types')) as kinds (stored, name)
    on kinds.stored::"char" = defaults.defaclobjtype
inner join pg_roles as owners on owners.oid = defaults.defaclrole
where owners.rolname = @login and defaults.defaclnamespace <> 0
