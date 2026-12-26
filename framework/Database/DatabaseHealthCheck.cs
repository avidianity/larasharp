using Larasharp.Framework.Database.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Database;

/// <summary>Asks the central database for one value. A failure names its reason without connection details.</summary>
internal sealed class DatabaseHealthCheck(IDatabaseManager manager) : IHealthCheck
{
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Health check translates database failures into Unhealthy status.")]
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var connection = manager.CentralConnection();
        try
        {
            using var scoped = (connection as DatabaseConnection)?.CreateScope();
            await (scoped ?? connection).OnWrite().ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            var driver = connection.Driver;
            return HealthCheckResult.Unhealthy(
                driver.DescribeConnectionFailure(error) ?? MigrationFailure.Describe(error, driver.DescribeFailure(error)), error);
        }
    }
}
