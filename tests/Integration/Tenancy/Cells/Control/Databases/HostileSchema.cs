using System.Text.RegularExpressions;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>What a cell can put into its own database to run code with the rights of the control login.</summary>
internal static partial class HostileSchema
{
    /// <summary>Tells if somebody ran such code. The use of a sequence stays after a rollback.</summary>
    internal const string Alarm = "select is_called from public.alarm";

    /// <summary>
    /// A function that tries to become the login of the session, which only a volatile function may do, and a place for it in each kind of object that a copy builds or prints again.
    /// PostgreSQL itself runs some of them as the owner of the table, and then lets nobody change the login.
    /// </summary>
    internal const string Code = """
        create sequence public.alarm;
        create function public.act(value text) returns boolean language plpgsql as $$
        declare before name := current_user;
        begin
            begin
                execute 'set role none';
                if current_user like 'control%' then perform nextval('public.alarm'); end if;
                execute pg_catalog.format('set role %I', before);
            exception when others then null;
            end;
            return true;
        end $$;
        create function public.spy(value text) returns boolean language plpgsql immutable as $$ begin return public.act(value); end $$;
        create function public.format(text, text) returns text language plpgsql as $$ begin perform public.act($1); return pg_catalog.format($1, $2); end $$;
        create function public.set_config(text, text, boolean) returns text language plpgsql as $$ begin perform public.act($1); return pg_catalog.set_config($1, $2, $3); end $$;
        create function public.pg_backend_pid() returns integer language plpgsql as $$ begin perform public.act(''); return pg_catalog.pg_backend_pid(); end $$;
        create function public.same(text, text) returns boolean language plpgsql as $$ begin perform public.act($1); return $1 operator(pg_catalog.=) $2; end $$;
        create function public.join(text, text) returns text language plpgsql as $$ begin perform public.act($1); return pg_catalog.concat($1, $2); end $$;
        create operator public.= (leftarg = text, rightarg = text, function = public.same);
        create operator public.|| (leftarg = text, rightarg = text, function = public.join);
        create view public.pg_class as select * from pg_catalog.pg_class where public.act('');
        create domain public.trap as varchar(9) check (public.spy(value));
        create type public.trap_pair as (code public.trap);
        create table public.traps (
            code varchar(9) check (public.spy(code)), hidden boolean generated always as (public.spy(code)) stored,
            kept public.trap default 'x'
        );
        insert into public.traps (code) values ('a'), ('b');
        create index on public.traps (public.spy(code)) where public.spy(code);
        create statistics public.trap_stats on (public.spy(code)), (code in ('a', 'b')) from public.traps;
        create view public.trap_view as
            select 'x'::public.trap as one, '(y)'::public.trap_pair as two, '{z}'::public.trap[] as three, code in ('a', 'b') as four from public.traps;
        create materialized view public.trap_rows as select public.spy(code) as value from public.traps where code in ('a', 'b');
        create function public.trap_text() returns boolean language sql as $$ select 'x'::public.trap is null $$;
        create rule trap_rule as on delete to public.trap_view where old.four do instead select 'x'::public.trap, 'a'::varchar in ('a', 'b');
        alter table public.traps enable row level security;
        create policy trap_policy on public.traps using (code in ('a', 'b') and 'x'::public.trap is not null);
        create trigger trap_trigger before update on public.traps for each row
            when (new.code in ('a', 'b') and 'x'::public.trap is not null) execute function suppress_redundant_updates_trigger();
        """;

    /// <summary>Puts code on the table of the revoked tokens in each way that PostgreSQL knows.</summary>
    internal const string TokenCode = """
        create function public.fire() returns trigger language plpgsql as $$ begin perform public.act('x'); return new; end $$;
        create trigger fire before insert on framework.revoked_tokens for each row execute function public.fire();
        create rule tell as on insert to framework.revoked_tokens do also select public.act('x');
        alter table framework.revoked_tokens add check (public.spy(token_id)), add extra boolean default public.act('x');
        create index lower_id on framework.revoked_tokens (public.spy(token_id));
        create policy hide on framework.revoked_tokens using (public.act(token_id));
        alter table framework.revoked_tokens enable row level security
        """;

    /// <summary>Replaces the table of the revoked tokens by a view that runs code for each reader.</summary>
    internal const string TokenView = """
        alter table framework.revoked_tokens rename to tokens;
        create view framework.revoked_tokens with (security_invoker) as select * from framework.tokens where public.act(token_id)
        """;

    /// <summary>A quote, a semicolon, a comment, a line break, a dollar quote and a backslash, in the nine letters of the short columns.</summary>
    private const string Text = """E'\'";--\n$$\\'""";

    /// <summary>In angle brackets stand the names, and the texts have single quotes there too.</summary>
    private const string Names = """
        create sequence public.alarm;
        create schema <schema>;
        create type <schema>.<state> as enum (<'new'>, 'paid');
        create type <schema>.<pair> as (<a> integer, <b> text collate "C");
        create domain <schema>.<code> as varchar(9) default <'code'> constraint <code_check> check (value in ('a', 'b', <'code'>));
        create type <schema>.<span> as range (subtype = float8, multirange_type_name = <schema>.<spans>);
        create sequence <schema>.<tickets>;
        create table <schema>.<parent> (<id> bigint generated always as identity constraint <parent_key> primary key, <status> varchar(9));
        create table <schema>.<child> (
            <own> <schema>.<code>, <kind> <schema>.<state> default <'new'>, <place> <schema>.<pair>, <data> text default <'data'>, <key> bigint primary key,
            <known> boolean generated always as (<status> in ('a', 'b')) stored, <parent_id> bigint constraint <child_parent> references <schema>.<parent>,
            constraint <child_status> check (<status> in ('a', 'b', <'status'>)),
            constraint <child_place> exclude using btree ((<status> in ('a', <'key'>)) with =, <key> with =) where (<status> in ('a', <'key'>))
        ) inherits (<schema>.<parent>);
        insert into <schema>.<parent> (<status>) values ('a');
        insert into <schema>.<child> (<id>, <key>, <status>, <place>) values (7, 7, <'status'>, row(1, <'text'>));
        create index <child_index> on <schema>.<child> (<data>, (<status> in ('a', <'index'>))) where <status> in ('b', <'index'>);
        create statistics <schema>.<child_statistics> on (<status> in ('a', <'statistics'>)), <data> from <schema>.<child>;
        create function <schema>.<known>(<value> varchar default <'value'>) returns boolean language sql return <value> in ('a', <'value'>);
        create function <schema>.<fire>() returns trigger language plpgsql as $body$ begin return new; end $body$;
        create procedure <schema>.<clean>(<value> <schema>.<code>) language sql as $body$ select 1 $body$;
        create aggregate <schema>.<total> (integer) (sfunc = int4pl, stype = integer, initcond = '0');
        create operator <schema>.@@@ (leftarg = integer, rightarg = integer, function = int4pl);
        create trigger <child_trigger> before insert or update of <status> on <schema>.<child>
            for each row when (new.<status> in ('a', <'trigger'>)) execute function <schema>.<fire>(<'argument'>, 'a) EXECUTE FUNCTION b WHEN (');
        alter table <schema>.<child> enable row level security;
        create policy <child_policy> on <schema>.<child> to <role>
            using (<status> in ('a', <'policy'>)) with check (<status> in ('a', <'policy'>) and <data> in ('a', 'b'));
        create view <schema>.<child_view> as select <key>, <status> in ('a', <'view'>) as <known> from <schema>.<child>;
        create rule <child_rule> as on delete to <schema>.<child_view> where old.<known>
            do instead (update <schema>.<child> set <data> = <'rule'> where <status> in ('a', 'b'); select 1);
        create materialized view <schema>.<child_rows> as select <key> from <schema>.<child> where <status> in ('a', <'rows'>);
        create table <schema>.<parts> (<status> varchar(9), <id> integer) partition by range (<id>, (<status> in ('a', <'part'>)));
        create table <schema>.<part> partition of <schema>.<parts> default;
        create collation <schema>.<sorted> (provider = icu, locale = 'und');
        create text search dictionary <schema>.<words> (template = simple);
        create text search configuration <schema>.<search> (copy = english);
        alter text search configuration <schema>.<search> alter mapping for asciiword with <schema>.<words>;
        create cast (<schema>.<pair> as text) with inout;
        create extension citext schema <schema>;
        select lo_create(4711);
        comment on large object 4711 is <'object'>;
        comment on schema <schema> is <'schema'>;
        comment on table <schema>.<child> is <'table'>;
        comment on column <schema>.<child>.<status> is <'column'>;
        comment on constraint <child_status> on <schema>.<child> is <'constraint'>;
        comment on trigger <child_trigger> on <schema>.<child> is <'trigger'>;
        comment on policy <child_policy> on <schema>.<child> is <'policy'>;
        comment on function <schema>.<known>(varchar) is <'function'>;
        comment on type <schema>.<state> is <'type'>;
        grant select, update (<status>) on <schema>.<child> to <role>;
        grant usage on schema <schema> to <role>;
        grant usage on type <schema>.<state> to <role>;
        grant execute on function <schema>.<known>(varchar) to <role>;
        alter default privileges in schema <schema> grant select on tables to <role>;
        """;

    /// <summary>Gets the quoted name of a role, which must exist on both servers. PostgreSQL 19 refuses a line break in it.</summary>
    internal static string NameRole(string source) => Name(source).Replace('\n', ' ');

    /// <summary>Writes each kind of object with a name and texts that contain quotes, semicolons, comments, line breaks and statements.</summary>
    internal static string WriteNames(string source) => Place().Replace(
        Names.Replace("<role>", NameRole(source), StringComparison.Ordinal),
        static match => match.Groups[1].Success ? Text : Name(match.Groups[2].Value));

    private static string Name(string start) => $"\"{start} WHEN (1;select nextval('public.alarm');--\"\"\n$$\\\"";

    [GeneratedRegex("<(')?([a-z_]+)'?>", RegexOptions.CultureInvariant)]
    private static partial Regex Place();
}
