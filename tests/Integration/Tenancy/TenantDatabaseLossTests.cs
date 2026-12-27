using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Removes the database of a tenant, and checks that every use names the tenant and the database.</summary>
[Trait("Category", "Integration")]
public sealed class TenantDatabaseLossTests
{
    private static readonly SqlQuery Names = SqlQuery.Raw("select name from items");

    private static readonly Func<IDatabaseConnection, Task>[] Uses =
    [
        static connection => connection.QueryAsync(Names, static row => row.GetString(0), Token),
        static connection => connection.OnWrite().ScalarAsync<string>(Names, Token),
        static connection => connection.TransactionAsync(static _ => Task.CompletedTask, cancellationToken: Token),
        static connection => connection.WithRawConnectionAsync(static (_, _, _) => Task.FromResult(true), cancellationToken: Token),
        static async connection =>
        {
            await foreach (var _ in connection.StreamAsync(Names, static row => row.GetString(0), Token).ConfigureAwait(false))
                Assert.Fail("A lost database has no rows.");
        },
    ];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryDatabase]
    public Task LostDatabaseIsNamedWithItsTenant(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(false);
        await DropAsync(app, app.DatabaseName("aa")).ConfigureAwait(false);
        var expected = $"Database '{app.DatabaseName("aa")}' of tenant 'aa' does not exist. Restore it from a backup.";

        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
        {
            var connection = scoped.GetRequiredService<IDatabaseConnection>();
            foreach (var use in Uses)
                Assert.Equal(expected, (await Assert.ThrowsAsync<TenancyException>(() => use(connection)).ConfigureAwait(false)).Message);
        })).ConfigureAwait(false);
        foreach (var command in (string[])["tenant:migrate", "tenant:migrate:status", "tenant:db:seed"])
        {
            var (exitCode, output) = await app.TryRunAsync(command, "--tenant=aa").ConfigureAwait(false);
            Assert.Equal(1, exitCode);
            Assert.Contains($"Tenant 'aa' failed: {expected}", output, StringComparison.Ordinal);
        }
    });

    [DatabaseTheory, EveryDatabase]
    public Task TransactionInTenantAFailingOnMissingTenantBNamesOnlyB(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        // Use prefix codes so the database name of tenant A is a prefix of tenant B.
        await app.CreateTenantsAsync("a1", "a12").ConfigureAwait(false);
        await DropAsync(app, app.DatabaseName("a12")).ConfigureAwait(false);
        var expected = $"Database '{app.DatabaseName("a12")}' of tenant 'a12' does not exist. Restore it from a backup.";

        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "a1", async tenantA =>
        {
            var error = await Assert.ThrowsAsync<TenancyException>(() => tenantA.GetRequiredService<IDatabaseConnection>().TransactionAsync(
                _ => TenancyWorkspace.InTenantAsync(services, "a12", static tenantB =>
                    tenantB.GetRequiredService<IDatabaseConnection>().QueryAsync(Names, static row => row.GetString(0), Token)),
                cancellationToken: Token)).ConfigureAwait(false);
            Assert.Equal(expected, error.Message);
            Assert.DoesNotContain("tenant 'a1'", error.Message, StringComparison.Ordinal);
        })).ConfigureAwait(false);
    });

    private static Task DropAsync(TenancyWorkspace app, string database)
    {
        if (app.Driver == "pgsql")
        {
            return app.UseAsync(services => services.GetRequiredService<IDatabaseManager>().CentralConnection()
                .ExecuteAsync(SqlQuery.Raw($"drop database {database} with (force)"), Token));
        }

        foreach (var file in Directory.GetFiles(app.Root, database + ".sqlite*", SearchOption.AllDirectories))
            File.Delete(file);
        return Task.CompletedTask;
    }
}
