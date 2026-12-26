select set_config('larasharp.login', @login, true), set_config('lock_timeout', '5s', true);
do $$
declare
    login text := current_setting('larasharp.login');
begin
    -- Only the operation that created this login knows its name.
    if exists (select from pg_roles where rolname = login) then
        execute format('drop role %I', login);
    end if;
end $$
