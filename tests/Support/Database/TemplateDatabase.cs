using Larasharp.Framework.Database;
using Npgsql;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Support.Database;

internal static class TemplateDatabase
{
    /// <summary>Runs a test on an empty database.</summary>
    internal static Task RunFreshAsync(string admin, Func<string, Task> test, CancellationToken cancellationToken) =>
        WithDatabaseAsync(admin, "fresh_", null, test, cancellationToken);

    /// <summary>Runs a test on a database that has the migrations of the starter application.</summary>
    internal static async Task RunAsync(string admin, Func<string, Task> test, CancellationToken cancellationToken)
    {
        var template = await DatabaseTemplates.GetAsync(admin, "starter", static async database =>
        {
            await MigrationCommand.RunAsync(["migrate"], database, "testing", cancellationToken: CancellationToken.None).ConfigureAwait(false);
            return ReadOnlyDictionary<string, string?>.Empty;
        }).ConfigureAwait(true);
        await RunCopyAsync(admin, template, test, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Runs a test on its own copy of a template.</summary>
    internal static Task RunCopyAsync(string admin, DatabaseTemplate template, Func<string, Task> test, CancellationToken cancellationToken) =>
        WithDatabaseAsync(admin, "test_", template.Name, test, cancellationToken);

    /// <summary>Runs one statement on the server.</summary>
    internal static async Task ExecuteAsync(string admin, string sql)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(admin) { Pooling = false }.ConnectionString);
        await using var lifetime = connection.ConfigureAwait(false);
        await connection.OpenAsync(CancellationToken.None).ConfigureAwait(false);
        await ExecuteAsync(connection, sql, CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task WithDatabaseAsync(
        string admin,
        string prefix,
        string? template,
        Func<string, Task> test,
        CancellationToken cancellationToken)
    {
        var database = prefix + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(admin) { Pooling = false };
        var connection = new NpgsqlConnection(settings.ConnectionString);
        await using var connectionLifetime = connection.ConfigureAwait(true);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(true);
        var create = template is null ? $"create database {database}" : $"create database {database} template {template}";
        await ExecuteAsync(connection, create, cancellationToken).ConfigureAwait(true);
        try
        {
            settings.Database = database;
            // Docker Desktop keeps a port for a minute after each connection and has about 10,000, so the suite must reuse connections.
            settings.Pooling = true;
            await test(settings.ConnectionString).ConfigureAwait(true);
        }
        finally
        {
            using (var pooled = new NpgsqlConnection(settings.ConnectionString))
                NpgsqlConnection.ClearPool(pooled);
            await ExecuteAsync(connection, $"drop database if exists {database} with (force)", CancellationToken.None).ConfigureAwait(true);
        }
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test helper executes trusted DDL with GUID-generated database identifiers.")]
    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(true);
    }
}
