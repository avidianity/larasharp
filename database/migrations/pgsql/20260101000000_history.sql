-- +migrate Up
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
    source_row jsonb := coalesce(following, previous);
    key_col text := 'id';
    exclude_args text[] := tg_argv;
    excluded text[];
    rec_id text;

begin
    if tg_nargs > 0 then
        if tg_argv[0] like 'pk=%' then
            key_col := substr(tg_argv[0], 4);
            exclude_args := tg_argv[1:tg_nargs - 1];
        elsif not (source_row ? 'id') and (source_row ? tg_argv[0]) then
            key_col := tg_argv[0];
            exclude_args := tg_argv[1:tg_nargs - 1];
        end if;
    end if;

    select coalesce(array_agg(key), array[]::text[]) into excluded
    from jsonb_object_keys(source_row) as key
    where key ~* '(secret|hash|password|token|credential|private_key|api_key)'
       or key = any(exclude_args);
    previous := previous - excluded;
    following := following - excluded;
    rec_id := coalesce(following->>key_col, previous->>key_col, md5(coalesce(following, previous)::text));

    if to_regclass('history.' || part) is null then
        perform pg_advisory_xact_lock(792640032);
        if to_regclass('history.' || part) is null then
            execute format('create table if not exists history.%I partition of history.changes for values from (%L) to (%L)',
                           part, first_day, first_day + interval '1 month');
        end if;
    end if;
    insert into history.changes values (
        tg_table_name, rec_id, tg_op,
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

-- +migrate Down
-- codeint-ignore-next-line drop -- Rolling back removes the audit tables this migration added; destructive commands are environment-guarded.
drop table public.security_audit, history.changes;
-- codeint-ignore-next-line drop -- Rolling back removes only the trigger functions this migration added.
drop function history.prevent_change(), history.stamp_audit(), history.capture();
-- codeint-ignore-next-line drop -- Fails instead of cascading when other objects still live in the schema.
drop schema history;
