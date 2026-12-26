-- The last column is the version that this server installs.
select extensions.extname::text, extensions.extversion, coalesce(available.default_version, '')
from pg_extension as extensions
left join pg_available_extensions as available on available.name = extensions.extname
where extensions.oid >= 16384
order by extensions.extname
