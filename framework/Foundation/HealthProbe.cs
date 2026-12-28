using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Larasharp.Framework.Foundation;

/// <summary>The health service links the caller token with each registration's timeout before it calls the check.</summary>
public static class HealthProbe
{
    private static readonly AsyncLocal<CancellationToken> Caller = new();

    /// <summary>Runs health checks with the caller's cancellation token.</summary>
    public static async Task<HealthReport> RunAsync(HealthCheckService checks, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(checks);
        Caller.Value = token;
        return await checks.CheckHealthAsync(token).ConfigureAwait(false);
    }

    /// <summary>Throws when the caller cancelled the health probe.</summary>
    public static void ThrowIfCanceled() => Caller.Value.ThrowIfCancellationRequested();
}
