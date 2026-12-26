using Larasharp.Framework.Database;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Databases;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Databases;

/// <summary>The control tool cannot reference the packages that own the tables, so this test compares both.</summary>
public sealed partial class AccessTableTests
{
    /// <summary>
    /// The columns that a way back does not look at. A new column belongs here only when its loss cannot make anything valid again.
    /// No command takes access away through one of these. A grant only gets a later end, and the browser that began a request can claim it again.
    /// </summary>
    private static readonly Dictionary<string, string[]> Harmless = new(StringComparer.Ordinal)
    {
        ["framework.revoked_tokens"] = [],
        ["framework.oauth_clients"] = ["secret_hash", "scopes"],
        ["framework.oauth_requests"] = ["browser_hash", "user_id", "client_id", "client_name", "redirect_uri", "scopes", "state", "challenge", "resource", "refreshable"],
        ["framework.oauth_grants"] = ["client_id", "user_id", "scopes", "resource", "refreshable", "created_at", "expires_at"],
        ["framework.oauth_codes"] = ["grant_id", "redirect_uri", "challenge", "expires_at"],
        ["framework.oauth_refresh_tokens"] = ["grant_id", "expires_at"],
        ["framework.oauth_consents"] = [],
    };

    /// <summary>A new table, column or migration fails here until somebody decides if a way back must bring it to the old database.</summary>
    [Fact]
    public void AWayBackKnowsEveryColumnOfTheTablesThatDecideAboutAccess()
    {
        var tables = MigrationsOf(typeof(OAuthSql).Assembly, "Larasharp.Framework.OAuth.Sql", "create_oauth_tables")
            .Concat(MigrationsOf(typeof(CellsTenancyServiceProvider).Assembly, "Larasharp.Framework.Tenancy.Cells.Sql", "create_revoked_tokens"))
            .SelectMany(static migration => Table().Matches(migration))
            .ToDictionary(static table => table.Groups[1].Value, static table => Column().Matches(table.Groups[2].Value).Select(static column => column.Groups[1].Value));
        var known = AccessTable.All.ToDictionary(static table => table.Name, static table => table.Columns.Concat(Harmless[table.Name]));

        Assert.Equal(Describe(tables), Describe(known));
    }

    [Fact]
    public void EachTableHasItsFiles()
    {
        foreach (var table in AccessTable.All)
        {
            Assert.Contains($"from only {table.Name} ", FileOf($"copy_read_{table.Files}"), StringComparison.Ordinal);
            Assert.Contains($" {table.Name} as ", FileOf($"copy_write_{table.Files}"), StringComparison.Ordinal);
            Assert.All(table.Columns, column => Assert.Contains(column, FileOf($"copy_read_{table.Files}") + FileOf($"copy_write_{table.Files}"), StringComparison.Ordinal));
        }

        static string FileOf(string name) => EmbeddedSql.Text(typeof(AccessTable).Assembly, "Larasharp.Framework.Tenancy.Control.Sql", "pgsql", name);
    }

    /// <summary>Gets the part of the migrations that makes the tables. The package must have no other migration for tenant databases.</summary>
    private static IEnumerable<string> MigrationsOf(Assembly package, string prefix, params string[] expected)
    {
        var migrations = package.GetManifestResourceNames()
            .Where(name => name.StartsWith($"{prefix}.pgsql.", StringComparison.Ordinal))
            .Select(name => name[$"{prefix}.pgsql.".Length..^".sql".Length])
            .Where(name => EmbeddedSql.Text(package, prefix, "pgsql", name).Contains("+migrate Up", StringComparison.Ordinal))
            .Except(["create_cell_tables"], StringComparer.Ordinal);
        Assert.Equal(expected, migrations);
        return expected.Select(name => EmbeddedSql.Text(package, prefix, "pgsql", name));
    }

    private static string[] Describe(IEnumerable<KeyValuePair<string, IEnumerable<string>>> tables) =>
        [.. tables.SelectMany(static table => table.Value.Select(column => $"{table.Key}.{column}")).Order(StringComparer.Ordinal)];

    [GeneratedRegex(@"create table (\S+) \((.*?)^\);", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Table();

    [GeneratedRegex(@"^\s+(?!primary key)([a-z_]+) [a-z]", RegexOptions.Multiline)]
    private static partial Regex Column();
}
