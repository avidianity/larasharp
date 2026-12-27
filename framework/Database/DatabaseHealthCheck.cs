using Larasharp.Framework.Database.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Data.Common;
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            var description = Describe(connection.Driver, error);
            return HealthCheckResult.Unhealthy(description, error is DbException { SqlState: "28P01" or "28000" } ? null : error);
        }
    }

    /// <summary>A server or a connection pooler can put the login and the address in its own text, so an unknown refusal gives only its code.</summary>
    private static string? Describe(IDatabaseDriver driver, Exception error) => driver.DescribeConnectionFailure(error) ?? error switch
    {
        DbException { SqlState: { } state } => $"The server refused the connection ({state}). The log has the details.",
        _ => MigrationFailure.Describe(error, driver.DescribeFailure(error)),
    };
}
