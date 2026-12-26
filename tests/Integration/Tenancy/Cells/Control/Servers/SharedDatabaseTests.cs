using Larasharp.Framework.Console;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Servers;

/// <summary>An administrator can have changed the databases that come with a server.</summary>
[Trait("Category", "Integration")]
[Collection(SharedDatabaseGroup.Name)]
public sealed class SharedDatabaseTests
{
    [DatabaseFact]
    public Task TheTemplateOfTheServerDoesNotMatter() => ControlledCell.RunAsync(async cell =>
    {
        // Nobody can copy a database while somebody is connected to it.
        var template = new NpgsqlConnection(cell.App.ServerOf("template1"));
        await using var lifetime = template.ConfigureAwait(false);
        await template.OpenAsync(CellApp.Token).ConfigureAwait(false);
        using var add = new NpgsqlCommand("create table public.left_by_an_administrator (id integer)", template);
        using var remove = new NpgsqlCommand("drop table public.left_by_an_administrator", template);
        await add.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
        try
        {
            await cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        }
        finally
        {
            await remove.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }

        Assert.Equal(
            ["UTF8"],
            await cell.App.ExecuteAsync($"select pg_encoding_to_char(encoding) from pg_database where datname = '{await cell.DatabaseOfAsync("acme").ConfigureAwait(false)}'").ConfigureAwait(false));
    });

    /// <summary>The printed command must repair what the check found. The central database and the cell use the same server under two addresses.</summary>
    [DatabaseTheory]
    [InlineData("central", "public", "Every login may create", 1)]
    [InlineData("central", "{cell}", "The login {cell} may create", 1)]
    [InlineData("postgres", "public", "Every login may create", 2)]
    [InlineData("template1", "{cell}", "The login {cell} may create", 2)]
    public Task ItReportsWhoMayPlantAFunction(string place, string grantee, string expected, int problems) => ControlledCell.RunAsync(async cell =>
    {
        var name = place == "central" ? new NpgsqlConnectionStringBuilder(cell.App.Workspace.Postgres).Database! : place;
        var login = grantee.Replace("{cell}", cell.Login.Name, StringComparison.Ordinal);
        var revoke = $"revoke create on schema public from {login}";
        await CellApp.QueryAsync($"grant create on schema public to {login}", cell.App.ServerOf(name)).ConfigureAwait(false);
        try
        {
            var (code, output) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);

            Assert.Equal(CommandExitCodes.Failure, code);
            Assert.Contains($"{expected.Replace("{cell}", cell.Login.Name, StringComparison.Ordinal)} objects in the schema public of database '{name}'", output, StringComparison.Ordinal);
            Assert.Contains($"Run in this database: {revoke}", output, StringComparison.Ordinal);
            Assert.Contains($"The check found {problems} problems.", output, StringComparison.Ordinal);
        }
        finally
        {
            await CellApp.QueryAsync(revoke, cell.App.ServerOf(name)).ConfigureAwait(false);
        }

        var (repaired, rest) = await cell.Control.RunAsync("server:check").ConfigureAwait(false);
        Assert.True(repaired == CommandExitCodes.Success, rest);
    });
}
