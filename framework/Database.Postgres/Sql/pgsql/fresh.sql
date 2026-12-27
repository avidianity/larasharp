create or replace function pg_temp.reset_application() returns void
language plpgsql as $$
begin
    if current_database() in ('postgres', 'template0', 'template1') then
        raise exception 'Refusing to reset a maintenance database';
    end if;
    drop schema if exists framework cascade;
    drop schema if exists history cascade;
    drop schema public cascade;
    create schema public;
end;
$$;

select pg_temp.reset_application();
