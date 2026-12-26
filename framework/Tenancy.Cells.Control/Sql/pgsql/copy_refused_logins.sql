-- codeint-ignore-file table-read-twice -- One part reads the login of a policy, and the other the owner of default privileges.
select format('the policy "%s" on %s names the login "%s"; name PUBLIC instead', policies.polname, policies.polrelid::regclass, logins.rolname)
from pg_policy as policies
inner join pg_roles as logins on logins.oid = any(policies.polroles)
where logins.rolname = @login
union all
select format('the login "%s" has default privileges; only "%s" may have them, and not for large objects', owners.rolname, @login)
from pg_default_acl as defaults
inner join pg_roles as owners on owners.oid = defaults.defaclrole
where owners.rolname <> @login or defaults.defaclobjtype = 'L'
union all
select format('the login "%s" has own settings in this database; only "%s" may have them', logins.rolname, @login)
from pg_db_role_setting as settings
inner join pg_database as databases on databases.oid = settings.setdatabase
inner join pg_roles as logins on logins.oid = settings.setrole
where databases.datname = current_database() and logins.rolname <> @login
