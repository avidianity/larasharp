select extensions.name::text, versions.version, versions.trusted or not versions.superuser
from pg_available_extensions as extensions
inner join pg_available_extension_versions as versions
    on versions.name = extensions.name and versions.version = extensions.default_version
where extensions.name = any(cast(@names as text []))
