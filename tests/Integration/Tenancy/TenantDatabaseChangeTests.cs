using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Changes the databases of tenants while an application uses them.</summary>
[Trait("Category", "Integration")]
public sealed class TenantDatabaseChangeTests
{
    private static readonly string[] Statements =
    [
        "set search_path to pg_catalog",
        "set statement_timeout to 12345",
        "set app.secret to 'of aa'",
        "create temporary table leftovers (id int)",
        "select pg_advisory_lock(4711)",
        "prepare leftover as select 1",
        "listen leftover",
    ];

    private static readonly string[] FileParts = ["", "-wal", "-shm"];
    private static readonly string[] DatabaseCommands = ["tenant:migrate", "tenant:db:seed", "tenant:migrate:rollback"];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryDatabase]
    public Task TenantThatMovesToAnotherDatabaseUsesItAtOnce(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb", "cc").ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            await AddAsync(services, "aa", "old").ConfigureAwait(false);
            await AddAsync(services, "bb", "of bb").ConfigureAwait(false);
            await AddAsync(services, "cc", "new").ConfigureAwait(false);
            var central = services.GetRequiredService<IDatabaseManager>().CentralConnection();
            var table = driver == "pgsql" ? "framework.tenants" : "tenants";
            await central.ExecuteAsync(SqlQuery.Raw($"update {table} set database_name = 'moved' where code = 'cc'"), Token).ConfigureAwait(false);
            await central.ExecuteAsync(SqlQuery.Raw($"update {table} set database_name = '{app.DatabaseName("cc")}' where code = 'aa'"), Token).ConfigureAwait(false);

            Assert.Equal(["new"], await NamesAsync(services, "aa").ConfigureAwait(false));
            Assert.Equal(["of bb"], await NamesAsync(services, "bb").ConfigureAwait(false));
        }).ConfigureAwait(false);
    });

    [DatabaseTheory, InlineData("pgsql")]
    public Task ChangedPasswordStopsNewConnectionsAndNeverUsesTheCentralUser(string driver)
    {
        var user = "u" + Guid.NewGuid().ToString("N");
        return TenancyDrivers.RunAsync(
            driver,
            async app =>
            {
                await CentralAsync(app, $"create role {user} login createdb password '{user}'").ConfigureAwait(false);
                await app.CreateTenantsAsync("aa").ConfigureAwait(false);
                await app.UseAsync(async services =>
                {
                    await AddAsync(services, "aa", "before").ConfigureAwait(false);
                    var central = services.GetRequiredService<IDatabaseManager>().CentralConnection();
                    await central.ExecuteAsync(SqlQuery.Raw($"alter role {user} password 'changed'"), Token).ConfigureAwait(false);
                    await central.QueryAsync(SqlQuery.Raw($"select pg_terminate_backend(pid) from pg_stat_activity where usename = '{user}'"), static row => row.GetBoolean(0), Token).ConfigureAwait(false);
                    var errors = new List<string>();
                    for (var round = 0; round < 3; round++)
                        errors.Add((await Assert.ThrowsAnyAsync<DbException>(() => NamesAsync(services, "aa")).ConfigureAwait(false)).ToString());
                    Assert.Contains(PostgresErrorCodes.InvalidPassword, errors[^1], StringComparison.Ordinal);
                    Assert.DoesNotContain("Password=", string.Concat(errors), StringComparison.OrdinalIgnoreCase);

                    await central.ExecuteAsync(SqlQuery.Raw($"alter role {user} password '{user}'"), Token).ConfigureAwait(false);
                    Assert.Equal(["before"], await NamesAsync(services, "aa").ConfigureAwait(false));
                }).ConfigureAwait(false);
                await CentralAsync(app, $"drop database {app.DatabaseName("aa")} with (force)").ConfigureAwait(false);
                await CentralAsync(app, $"drop role {user}").ConfigureAwait(false);
            },
            $"TENANCY_DB_USERNAME={user}\nTENANCY_DB_PASSWORD={user}");
    }

    [DatabaseTheory, InlineData("pgsql")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The statements are constants of this test.")]
    public Task ScopeLeavesNoSessionStateOnThePooledConnection(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            var process = 0;
            await TenancyWorkspace.InTenantAsync(services, "aa", scoped => scoped.GetRequiredService<IDatabaseConnection>().WithRawConnectionAsync(async (raw, _, token) =>
            {
                process = ((NpgsqlConnection)raw).ProcessID;
                foreach (var statement in Statements)
                {
                    using var command = new NpgsqlCommand(statement, (NpgsqlConnection)raw);
                    await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                return true;
            }, cancellationToken: Token)).ConfigureAwait(false);

            await TenancyWorkspace.InTenantAsync(services, "aa", scoped => scoped.GetRequiredService<IDatabaseConnection>().WithRawConnectionAsync(async (raw, _, token) =>
            {
                Assert.Equal(process, ((NpgsqlConnection)raw).ProcessID);
                using var command = new NpgsqlCommand(
                    """
                    select concat_ws('|', current_setting('search_path'), current_setting('statement_timeout'), coalesce(current_setting('app.secret', true), ''),
                        to_regclass('pg_temp.leftovers'), (select count(*) from pg_locks where locktype = 'advisory' and pid = pg_backend_pid()),
                        (select count(*) from pg_prepared_statements where name = 'leftover'), (select count(*) from pg_listening_channels()))
                    """, (NpgsqlConnection)raw);
                Assert.Equal("\"$user\", public|0||0|0|0", await command.ExecuteScalarAsync(token).ConfigureAwait(false));
                return true;
            }, cancellationToken: Token)).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }, "TENANCY_DB_MAX_POOL_SIZE=1");

    [Fact]
    public Task DeletedDatabaseFileFailsAndIsNeverReplacedByAnEmptyOne() => TenancyDrivers.RunAsync("sqlite", async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            await AddAsync(services, "aa", "of aa").ConfigureAwait(false);
            await AddAsync(services, "bb", "of bb").ConfigureAwait(false);
            var file = Directory.GetFiles(app.Root, app.DatabaseName("aa") + ".sqlite", SearchOption.AllDirectories).Single();
            var backup = file + ".backup";
            await TenancyWorkspace.InTenantAsync(services, "aa", scoped =>
                scoped.GetRequiredService<IDatabaseConnection>().ExecuteAsync($"vacuum into {backup}", Token)).ConfigureAwait(false);
            await AddAsync(services, "aa", "after the backup").ConfigureAwait(false);
            foreach (var part in FileParts)
                File.Delete(file + part);

            await Assert.ThrowsAsync<FileNotFoundException>(() => NamesAsync(services, "aa")).ConfigureAwait(false);
            await Assert.ThrowsAsync<FileNotFoundException>(() => AddAsync(services, "aa", "lost")).ConfigureAwait(false);
            Assert.Equal(["of bb"], await NamesAsync(services, "bb").ConfigureAwait(false));
            foreach (var command in DatabaseCommands)
            {
                var (exitCode, output) = await app.TryRunAsync(command, "--tenant=aa", "--force").ConfigureAwait(false);
                Assert.NotEqual(0, exitCode);
                Assert.Contains("Failed: aa", output, StringComparison.Ordinal);
                Assert.DoesNotContain("Run 'migrate' to create it", output, StringComparison.Ordinal);
                Assert.False(File.Exists(file), command);
            }

            File.Move(backup, file);
            Assert.Equal(["of aa"], await NamesAsync(services, "aa").ConfigureAwait(false));
        }).ConfigureAwait(false);
    });

    private static Task CentralAsync(TenancyWorkspace app, string sql) => app.UseAsync(services =>
        services.GetRequiredService<IDatabaseManager>().CentralConnection().ExecuteAsync(SqlQuery.Raw(sql), Token));

    private static Task AddAsync(IServiceProvider services, string code, string name) => TenancyWorkspace.InTenantAsync(services, code, scoped =>
        scoped.GetRequiredService<IDatabaseConnection>().ExecuteAsync($"insert into items (id, name) values ({name}, {name})", Token));

    private static async Task<IReadOnlyList<string>> NamesAsync(IServiceProvider services, string code)
    {
        IReadOnlyList<string> names = [];
        await TenancyWorkspace.InTenantAsync(services, code, async scoped => names = await scoped.GetRequiredService<IDatabaseConnection>()
            .QueryAsync(SqlQuery.Raw("select name from items order by id"), static row => row.GetString(0), Token).ConfigureAwait(false)).ConfigureAwait(false);
        return names;
    }
}
