select
    set_config('larasharp.login', @login, true), set_config('larasharp.attribute', case when @can_login then 'login' else 'nologin' end, true),
    set_config('lock_timeout', '5s', true);
do $$
declare
    login text := current_setting('larasharp.login');
begin
    if exists (select from pg_roles where rolname = login) then
        execute format('alter role %I %s', login, current_setting('larasharp.attribute'));
    end if;
end $$
