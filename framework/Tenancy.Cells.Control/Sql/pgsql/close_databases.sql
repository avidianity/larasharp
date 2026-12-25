select set_config('larasharp.databases', cast(cast(@databases as text[]) as text), true);
do $$
declare
    known name;
begin
    for known in
        select datname from pg_database
        where datname = any(current_setting('larasharp.databases')::text[]) and has_database_privilege('public', oid, 'connect, temporary')
        order by datname
    loop
        execute format('revoke all on database %I from public', known);
    end loop;
end $$
