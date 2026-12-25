select set_config('larasharp.login', @login, true), set_config('larasharp.verifier', @verifier, true);
do $$
declare
    login text := current_setting('larasharp.login');
begin
    if not exists (select from pg_roles where rolname = login) then
        execute format('create role %I', login);
    end if;
    execute format('alter role %I login password %L', login, current_setting('larasharp.verifier'));
    execute format('grant %I to current_user with inherit true, set true', login);
end $$
