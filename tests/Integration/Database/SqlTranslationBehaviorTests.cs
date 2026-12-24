using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed class SqlTranslationBehaviorTests
{
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task TranslatedMigrationsAndQueriesProduceIdenticalResultsOnPostgresAndSqlite() =>
        TemplateDatabase.RunAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            async pgConnString =>
            {
                var ct = TestContext.Current.CancellationToken;
                var dir = Path.Combine(Path.GetTempPath(), "larasharp-sql-parity-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    SeedSourceFiles(dir);
                    var translator = new SqlTranslator([new SqliteTranslationTarget()]);
                    var report = translator.TranslateDirectory(dir, "pgsql", ["sqlite"]);
                    Assert.True(report.Succeeded, string.Join('\n', report.Diagnostics.Select(static d => d.Format())));

                    var pgResults = await RunScenarioAsync(
                        new PostgresDatabaseDriver(),
                        DatabaseConnectionOptions.FromConnectionString("default", "pgsql", pgConnString),
                        dir,
                        ct).ConfigureAwait(false);

                    var sqliteDbPath = Path.Combine(dir, "parity.sqlite");
                    var sqliteResults = await RunScenarioAsync(
                        new SqliteDatabaseDriver(),
                        DatabaseConnectionOptions.FromConnectionString("default", "sqlite", $"Data Source={sqliteDbPath}"),
                        dir,
                        ct).ConfigureAwait(false);

                    Assert.Equal(pgResults.UpsertEmail, sqliteResults.UpsertEmail);
                    Assert.Equal(pgResults.SearchRows, sqliteResults.SearchRows);
                    Assert.Equal(pgResults.AnalyticsRows, sqliteResults.AnalyticsRows);
                    Assert.Equal(pgResults.NullOrderIds, sqliteResults.NullOrderIds);
                    Assert.Equal(pgResults.UpdatedScore, sqliteResults.UpdatedScore);
                    Assert.Equal(pgResults.DeletedId, sqliteResults.DeletedId);
                }
                finally
                {
                    if (Directory.Exists(dir))
                        Directory.Delete(dir, recursive: true);
                }
            },
            TestContext.Current.CancellationToken);

    private static async Task<ScenarioResults> RunScenarioAsync(
        IDatabaseDriver driver,
        DatabaseConnectionOptions options,
        string dir,
        CancellationToken ct)
    {
        var dbDir = Path.Combine(dir, "database");
        await MigrationCommand.RunAsync(
            ["migrate:fresh", "--seed"],
            options,
            driver,
            environment: "testing",
            directory: dbDir,
            options: new MigrationOptions(RequireHistoryTriggers: false),
            cancellationToken: ct).ConfigureAwait(false);

        var source = driver.CreateDataSource(options);
        await using (source.ConfigureAwait(false))
        {
            var db = new DatabaseConnection("default", driver, source, directory: dbDir);
            await using (db.ConfigureAwait(false))
            {
                var upsertEmail = await db.ScalarFileAsync<string>(
                    "upsert_account",
                    [("email", "alice@example.com"), ("tier", "pro")],
                    ct).ConfigureAwait(false);

                var since = new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero);
                var searchRows = await db.QueryFileAsync(
                    "search_accounts",
                    static r => $"{r.GetString(0)}|{r.GetString(1)}|{r.GetInt32(2)}|{r.GetString(3)}",
                    [("search", "%EXAMPLE.COM"), ("since", since)],
                    ct).ConfigureAwait(false);

                var analyticsRows = await db.QueryFileAsync(
                    "analytics",
                    static r => $"{r.GetString(0)}|{r.GetInt64(1)}|{r.GetInt64(2)}|{r.GetString(3)}",
                    cancellationToken: ct).ConfigureAwait(false);

                var nullOrderIds = await db.QueryFileAsync(
                    "null_order",
                    static r => r.GetString(0),
                    cancellationToken: ct).ConfigureAwait(false);

                var updatedScore = await db.ScalarFileAsync<int>(
                    "update_from",
                    [("bonus", 5)],
                    ct).ConfigureAwait(false);

                var deletedId = await db.ScalarFileAsync<string>(
                    "delete_returning",
                    [("email", "charlie@example.com")],
                    ct).ConfigureAwait(false);

                return new ScenarioResults(
                    upsertEmail ?? string.Empty,
                    [.. searchRows],
                    [.. analyticsRows],
                    [.. nullOrderIds],
                    updatedScore,
                    deletedId ?? string.Empty);
            }
        }
    }

    private static void SeedSourceFiles(string dir)
    {
        Write(dir, "migrations", "20260101000001_accounts.sql", """
            -- +migrate Up
            create table public.accounts (
                id bigint generated always as identity primary key,
                external_id uuid not null default gen_random_uuid(),
                email text collate "C" not null unique,
                display_name text,
                active boolean not null default true,
                score integer,
                meta jsonb not null,
                created_at timestamptz not null default now()
            );
            comment on table public.accounts is 'Application accounts';
            create index idx_accounts_email_lower on public.accounts (lower(email)) where active is true;
            create table public.bonuses (
                account_email text not null references public.accounts (email) on delete cascade,
                extra integer not null
            );
            -- +migrate Down
            drop table if exists public.bonuses;
            drop table if exists public.accounts;
            """);

        Write(dir, "migrations", "20260101000002_display_name_required.sql", """
            -- +migrate Up
            alter table public.accounts alter column display_name set default 'Anonymous';
            -- +migrate Down
            alter table public.accounts alter column display_name drop default;
            """);

        Write(dir, "queries", "seed.sql", """
            insert into public.accounts (email, display_name, active, score, meta, created_at) values
                ('alice@example.com', 'Alice', true, 10, '{"tier":"free"}', '2026-01-05T00:00:00.0000000Z'),
                ('bob@example.com', 'Bob', true, null, '{"tier":"pro"}', '2026-01-08T00:00:00.0000000Z'),
                ('charlie@example.com', 'Charlie', false, 30, '{"tier":"pro"}', '2026-01-01T00:00:00.0000000Z');
            insert into public.bonuses (account_email, extra) values ('alice@example.com', 7);
            """);

        Write(dir, "queries", "upsert_account.sql", """
            insert into public.accounts (email, display_name, active, score, meta, created_at)
            values (@email, 'Alice Updated', true, 20, '{"tier":"pro"}', '2026-01-09T00:00:00.0000000Z')
            on conflict (email) do update set score = excluded.score, meta = excluded.meta
            returning email;
            """);

        Write(dir, "queries", "search_accounts.sql", """
            select
                email,
                coalesce(display_name, 'none') as name,
                greatest(score, 15, null) as floor_score,
                meta ->> 'tier' as tier
            from public.accounts
            where email like 'a%'
              and email ilike @search
              and created_at + interval '7 days' >= @since
            order by email asc;
            """);

        Write(dir, "queries", "analytics.sql", """
            with active_accounts as (
                select email, score, meta ->> 'tier' as tier
                from public.accounts
                where active is true
            )
            select
                tier,
                count(*) as total,
                count(*) filter (where score is not null) as scored,
                string_agg(email, ',' order by email asc) as emails
            from active_accounts
            group by tier
            order by tier collate "C" asc;
            """);

        Write(dir, "queries", "null_order.sql", """
            select email from public.accounts order by score asc, email asc;
            """);

        Write(dir, "queries", "update_from.sql", """
            update public.accounts
            set score = accounts.score + b.extra + @bonus
            from public.bonuses as b
            where accounts.email = b.account_email
            returning accounts.score;
            """);

        Write(dir, "queries", "delete_returning.sql", """
            delete from public.accounts where email = @email returning email;
            """);
    }

    private static void Write(string root, string kind, string fileName, string content)
    {
        var path = Path.Combine(root, "database", kind, "pgsql", fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private sealed record ScenarioResults(
        string UpsertEmail,
        string[] SearchRows,
        string[] AnalyticsRows,
        string[] NullOrderIds,
        int UpdatedScore,
        string DeletedId);
}
