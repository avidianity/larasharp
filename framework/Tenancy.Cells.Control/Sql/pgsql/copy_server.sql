select
    (pg_control_system()).system_identifier::text,
    pg_postmaster_start_time()::text,
    current_setting('server_version_num')::integer / 10000,
    pg_is_in_recovery(),
    roles.rolsuper,
    roles.rolsuper or roles.rolbypassrls,
    roles.rolsuper or roles.rolcreatedb,
    roles.rolsuper or roles.rolcreaterole,
    pg_backend_pid(),
    roles.rolname::text
from pg_roles as roles
where roles.rolname = current_user
