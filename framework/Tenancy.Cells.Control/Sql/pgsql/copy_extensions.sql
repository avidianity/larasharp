select
    format('pg_extension %s', extensions.oid),
    'extension',
    extensions.extname::text,
    concat_ws(' ', extensions.extversion, extensions.extnamespace::regnamespace)
from pg_extension as extensions
where extensions.oid >= 16384
