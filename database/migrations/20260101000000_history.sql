create schema history;

create table history.changes (
    table_name text not null,
    record_id text not null,
    action text not null,
    before_row jsonb,
    after_row jsonb,
    actor text not null,
    request_id text not null,
    occurred_at timestamptz not null
) partition by range (occurred_at);

create function history.capture() returns trigger
language plpgsql security definer set search_path = pg_catalog set timezone = 'UTC' as $$
declare
    stamp timestamptz := clock_timestamp();
    first_day date := date_trunc('month', stamp)::date;
    part text := 'changes_' || to_char(first_day, 'YYYY_MM');
    previous jsonb := to_jsonb(old);
    following jsonb := to_jsonb(new);
    excluded text[];

begin
    select coalesce(array_agg(key), array[]::text[]) into excluded
    from jsonb_object_keys(coalesce(following, previous)) as key
    where key ~* '(secret|hash|password|token|credential|private_key|api_key)'
       or key = any(tg_argv);
    previous := previous - excluded;
    following := following - excluded;

    if to_regclass('history.' || part) is null then
        perform pg_advisory_xact_lock(792640032);
        execute format('create table if not exists history.%I partition of history.changes for values from (%L) to (%L)',
                       part, first_day, first_day + interval '1 month');
    end if;
    insert into history.changes values (
        tg_table_name, coalesce(following->>'id', previous->>'id'), tg_op,
        previous, following, nullif(current_setting('app.actor', true), ''),
        nullif(current_setting('app.request_id', true), ''), stamp
    );
    return null;
end;
$$;

create table public.security_audit (
    actor text not null,
    request_id text not null,
    occurred_at timestamptz not null,
    event text not null check (event ~ '^[a-z][a-z_.]{0,62}$'),
    succeeded boolean not null
);

create function history.stamp_audit() returns trigger language plpgsql as $$
begin
    new.actor := nullif(current_setting('app.actor', true), '');
    new.request_id := nullif(current_setting('app.request_id', true), '');
    new.occurred_at := clock_timestamp();
    return new;
end;
$$;

create trigger audit_context before insert on public.security_audit
for each row execute function history.stamp_audit();

create function history.prevent_change() returns trigger language plpgsql as $$
begin
    raise exception 'Security audit is append-only';
end;
$$;

create trigger append_only before update or delete or truncate on public.security_audit
for each statement execute function history.prevent_change();
