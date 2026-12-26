using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

/// <summary>Migrations as a developer usually writes them. None of them may ever be refused.</summary>
public sealed class OrdinaryMigrationTests
{
    private const string Seed = "create table seeds (id int primary key); insert into seeds values (1), (2) on conflict do nothing";

    /// <summary>These also pass when another pending migration inserts rows.</summary>
    public static TheoryData<string> Tables =>
    [
        "create table items (id bigint generated always as identity primary key, public_id uuid not null default gen_random_uuid(), other_id uuid default uuidv7())",
        "create table items (id bigserial primary key, at timestamptz not null default now(), seen timestamptz default current_timestamp, day date default current_date, author text default current_user)",
        "create table items (active boolean not null default true, count int not null default 0, rate numeric(5, 2) default 1.5, note text default '', wait interval default '1 day')",
        "create table items (data jsonb not null default '{}', more jsonb default '[]'::jsonb, tags text[] not null default '{}', names text[] default array[]::text[])",
        "create table items (state text not null default 'open' check (state in ('open', 'closed')), rank int check (rank between 1 and 5), price numeric check (price >= 0 and price < 1000))",
        "create table items (mood mood not null default 'a' check (mood <> 'b'), other mood check (other in ('a'::mood, 'b'::mood)))",
        "create table items (starts date not null, ends date, check (ends is null or ends > starts), constraint short check (ends - starts < 100))",
        "create table items (a int, b int, check ((a is null) <> (b is null)), check (case when a > 1 then b is not null else true end), check (coalesce(a, b) is distinct from 0))",
        "create table items (price numeric not null, amount int not null, total numeric generated always as (price * amount) stored)",
        "create table items (first text, last text, name text generated always as (first || ' ' || last) stored, code text not null check (code ~ '^[a-z]+$' and code not like '%-'))",
        "create table items (id int primary key, deleted_at timestamptz, code text); create unique index on items (code) where deleted_at is null; create index on items (id desc, code)",
        "create table items (id int, data jsonb); create index on items using gin (data jsonb_path_ops); create index on items ((data ->> 'kind')) where data ? 'kind'",
        "create table items (id int primary key); alter table items add column at timestamptz not null default now(), add column uid uuid default gen_random_uuid(), add check (id > 0)",
        "create table events (id bigint, at date not null, primary key (id, at)) partition by range (at); create table events_one partition of events for values from ('2026-01-01') to ('2027-01-01')",
        "create table posts (id int primary key); create table tags (id int primary key, name text unique); create table post_tag (post_id int references posts on delete cascade, tag_id int references tags on delete cascade, primary key (post_id, tag_id)); create index on post_tag (tag_id)",
        "create table roles (id int primary key); create table role_user (user_id int not null references users (id) on delete cascade, role_id int not null references roles (id), primary key (user_id, role_id))",
        "create table roles (id int primary key, name text not null unique); insert into roles (id, name) values (1, 'admin'), (2, 'member') on conflict do nothing",
        "create table roles (id int primary key, name text); insert into roles values (1, 'a') on conflict (id) do update set name = excluded.name returning id",
        "create table items (until timestamptz not null default now() + make_interval(days => 7), body text, words tsvector generated always as (to_tsvector('english'::regconfig, body)) stored)",
        "create sequence order_no; create table items (id bigint default nextval('order_no'::regclass), other bigint default nextval('order_no'::pg_catalog.regclass))",
        "create table items (payload text check (payload is json), object text check (payload is json object with unique keys), other text check (other is not json array), at timestamptz check (isfinite(at)))",
        "alter table users add column note text, add column active boolean not null default true, add column at timestamptz default now(), add column m mood",
    ];

    /// <summary>With an insert, a function, operator class or type of these needs its schema or is refused.</summary>
    public static TheoryData<string> TablesWithoutInsert =>
    [
        "create table items (code text check (length(code) > 0 and char_length(code) <= 50), other text check (lower(other) = other), data jsonb check (jsonb_typeof(data) = 'object'))",
        "create table items (a int, b int, check (num_nonnulls(a, b) = 1), check (greatest(a, b) < 10), tags text[] check (cardinality(tags) < 5 and tags[1] <> ''))",
        "create table items (at timestamp default (now() at time zone 'utc'), day date default (now() + interval '1 day')::date, year int check (year <= 2100), code text default md5(random()::text))",
        "create table items (body text, words tsvector generated always as (to_tsvector('english', coalesce(body, ''))) stored); create index on items using gin (words); create index on items using gin (to_tsvector('english', body))",
        "create table items (code text, at timestamp); create unique index on items (lower(code)); create index on items (date_trunc('day', at)); create index on items ((extract(year from at)))",
        "create table items (id int, email text); alter table items add constraint email check (email ~* '^.+@.+$' and trim(email) = email), add column size int generated always as (length(email)) stored",
        "create sequence numbers; create table items (id int primary key default nextval('numbers')); alter table items add column number int default nextval('numbers')",
        "create table items (email citext unique, place vector(3), code text default app.next_code()); create index on items using hnsw (place vector_cosine_ops); alter table items add column nick citext",
        "create table items (room int, during tstzrange, starts timestamptz, ends timestamptz, exclude using gist (room with =, during with &&), exclude using gist (tstzrange(starts, ends) with &&))",
        "create table items (id int, team_id int); alter table items enable row level security; create policy team on items using (team_id = current_setting('app.team')::int)",
        "create table events (id int, at timestamptz) partition by hash (id); create table events_one partition of events for values with (modulus 2, remainder 0)",
        "create view names as select id, app.f(name) as name from users where rank > (select 1)",
    ];

    [Theory]
    [MemberData(nameof(Tables))]
    public void AnOrdinaryMigrationIsAcceptedWithAndWithoutASeed(string sql)
    {
        Assert.Empty(Checked.Sql(sql));
        Assert.Empty(Checked.Files(Seed, sql));
    }

    [Theory]
    [MemberData(nameof(TablesWithoutInsert))]
    public void AnOrdinaryMigrationIsAccepted(string sql) => Assert.Empty(Checked.Sql(sql));
}
