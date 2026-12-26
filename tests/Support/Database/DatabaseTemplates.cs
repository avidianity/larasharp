using Npgsql;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Support.Database;

/// <summary>Databases that the first test of each kind prepares, and that the other tests copy. A test assembly that uses them registers this as an assembly fixture, which drops them.</summary>
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "The test runner needs a public fixture.")]
public sealed class DatabaseTemplates : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<(string Admin, string Kind), Lazy<Task<DatabaseTemplate>>> Templates = new();

    public async ValueTask DisposeAsync()
    {
        foreach (var ((admin, _), template) in Templates)
        {
            // A preparation that failed has dropped its database.
            await ((Task)template.Value).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (template.Value.IsCompletedSuccessfully)
                await TemplateDatabase.ExecuteAsync(admin, $"drop database if exists {(await template.Value.ConfigureAwait(false)).Name} with (force)").ConfigureAwait(false);
        }

        Templates.Clear();
    }

    /// <summary>Gets the template of a kind. The first call creates an empty database, and gives its connection string to <paramref name="prepare"/>, which returns the files that belong to the database.</summary>
    internal static Task<DatabaseTemplate> GetAsync(string admin, string kind, Func<string, Task<IReadOnlyDictionary<string, string?>>> prepare) =>
        Templates.GetOrAdd((admin, kind), _ => new(() => StartAsync(admin, prepare))).Value;

    /// <summary>The preparation belongs to no test, so it must not see the scope or the cancellation of the test that comes first.</summary>
    private static Task<DatabaseTemplate> StartAsync(string admin, Func<string, Task<IReadOnlyDictionary<string, string?>>> prepare)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Run(() => PrepareAsync(admin, prepare));
    }

    private static async Task<DatabaseTemplate> PrepareAsync(string admin, Func<string, Task<IReadOnlyDictionary<string, string?>>> prepare)
    {
        var name = $"template_{Guid.NewGuid():N}";
        await TemplateDatabase.ExecuteAsync(admin, $"create database {name}").ConfigureAwait(false);
        try
        {
            var files = await prepare(new NpgsqlConnectionStringBuilder(admin) { Database = name, Pooling = false }.ConnectionString).ConfigureAwait(false);
            // PostgreSQL copies only a database without connections, and no test may change what the others copy.
            await TemplateDatabase.ExecuteAsync(admin, $"alter database {name} allow_connections false").ConfigureAwait(false);
            await TemplateDatabase.ExecuteAsync(admin, $"select pg_terminate_backend(pid, 10000) from pg_stat_activity where datname = '{name}'").ConfigureAwait(false);
            return new DatabaseTemplate(name, files);
        }
        catch
        {
            await TemplateDatabase.ExecuteAsync(admin, $"drop database if exists {name} with (force)").ConfigureAwait(false);
            throw;
        }
    }
}
