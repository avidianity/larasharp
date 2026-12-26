using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Tests.Support.Bootstrap;

/// <summary>Seeds through the services of the application, as the seeder of an application may do.</summary>
internal sealed class ServiceSeeder : ISeeder
{
    public const string Reference = "seeded";

    public async Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var services = ServiceScope.Services;
        var cached = await services.Cache.RememberAsync("seeder", TimeSpan.FromMinutes(1), static () => Task.FromResult(Reference), cancellationToken: cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(SqlQuery.From($"insert into seeded_orders (reference) values ({cached})"), cancellationToken).ConfigureAwait(false);
        await services.Queue.DispatchAsync(new ProcessJourneyOrderJob { Reference = cached }, cancellationToken).ConfigureAwait(false);
    }
}
