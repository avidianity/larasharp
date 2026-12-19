using Larasharp.Framework.Database;
using Dapper;
using Npgsql;

namespace Larasharp.Tests.Support.Database;

internal static class TemplateDatabase
{
    internal static async Task RunAsync(string admin, Func<string, Task> test, CancellationToken cancellationToken)
    {
        var template = "template_" + Guid.NewGuid().ToString("N");
        var clone = "test_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(admin) { Pooling = false };
        var connection = new NpgsqlConnection(settings.ConnectionString);
        await using var connectionLifetime = connection.ConfigureAwait(true);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(true);
        await ExecuteAsync(connection, $"create database {template}", cancellationToken).ConfigureAwait(true);
        try
        {
            settings.Database = template;
            await MigrationCommand.RunAsync(["migrate"], settings.ConnectionString, "testing", cancellationToken: cancellationToken).ConfigureAwait(true);
            await ExecuteAsync(connection, $"create database {clone} template {template}", cancellationToken).ConfigureAwait(true);
            settings.Database = clone;
            await test(settings.ConnectionString).ConfigureAwait(true);
        }
        finally
        {
            await ExecuteAsync(connection, $"drop database if exists {clone} with (force)", CancellationToken.None).ConfigureAwait(true);
            await ExecuteAsync(connection, $"drop database {template}", CancellationToken.None).ConfigureAwait(true);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition(sql, cancellationToken: cancellationToken)).ConfigureAwait(true);
    }
}
