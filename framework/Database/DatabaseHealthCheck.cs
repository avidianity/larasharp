using Larasharp.Framework.Foundation;
using Larasharp.Framework.Database.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Database;

/// <summary>Asks the central database for one value. A failure names its reason without connection details.</summary>
internal sealed class DatabaseHealthCheck(IServiceProvider services) : IHealthCheck
{
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Health check translates database failures into Unhealthy status.")]
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var options = services.GetService<DatabaseOptions>();
        if (options is not null && !DatabaseOptions.IsRequired(services))
            return HealthCheckResult.Healthy();
        var connection = services.GetRequiredService<IDatabaseManager>().CentralConnection();
        try
        {
            using var scoped = (connection as DatabaseConnection)?.CreateScope();
            await (scoped ?? connection).OnWrite().ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (OperationCanceledException canceled) when (cancellationToken.IsCancellationRequested)
        {
            HealthProbe.ThrowIfCanceled();
            // The limit of the check can end before the connection is there, and the driver then reports only that it was canceled.
            var timeout = new TimeoutException("The database gave no answer in time.", canceled);
            if (connection.Driver.DescribeConnectionFailure(timeout) is not { } reason)
                throw;
            return HealthCheckResult.Unhealthy(reason, timeout);
        }
        catch (Exception error)
        {
            HealthProbe.ThrowIfCanceled();
            return HealthCheckResult.Unhealthy(Describe(connection.Driver, error), error);
        }
    }

    /// <summary>A server or a connection pooler can put the login and the address in its own text, so an unknown refusal gives only its code.</summary>
    private static string? Describe(IDatabaseDriver driver, Exception error) => driver.DescribeConnectionFailure(error) ?? error switch
    {
        DbException { SqlState: { } state } => $"The server refused the connection ({state}). The log has the details.",
        _ => MigrationFailure.Describe(error, driver.DescribeFailure(error)),
    };
}
