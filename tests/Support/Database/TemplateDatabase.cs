using Larasharp.Framework.Database;
using System.Diagnostics.CodeAnalysis;
using Npgsql;

namespace Larasharp.Tests.Support.Database;

internal static class TemplateDatabase
{
    internal static Task RunFreshAsync(string admin, Func<string, Task> test, CancellationToken cancellationToken) =>
        WithDatabaseAsync(admin, "fresh_", null, test, cancellationToken);

    internal static Task RunAsync(string admin, Func<string, Task> test, CancellationToken cancellationToken) =>
        WithDatabaseAsync(admin, "template_", null, async template =>
        {
            await MigrationCommand.RunAsync(["migrate"], template, "testing", cancellationToken: cancellationToken).ConfigureAwait(true);
            var templateName = new NpgsqlConnectionStringBuilder(template).Database!;
            await WithDatabaseAsync(admin, "test_", templateName, test, cancellationToken).ConfigureAwait(true);
        }, cancellationToken);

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
            // A database that becomes a template must have no open connection when it is copied.
            settings.Pooling = prefix != "template_";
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
