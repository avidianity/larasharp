select set_config('larasharp.login', @login, true);
do $$
declare
    login text := current_setting('larasharp.login');
begin
    if exists (select from pg_roles where rolname = login) then
        execute format('reassign owned by %I to current_user', login);
        -- After the line above this removes only the rights of the login.
        execute format('drop owned by %I', login);
        -- Only the operation that created this login knows its name.
        execute format('drop role %I', login);
    end if;
end $$
