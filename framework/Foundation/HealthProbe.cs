using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Larasharp.Framework.Foundation;

/// <summary>The health service links the caller token with each registration's timeout before it calls the check.</summary>
internal static class HealthProbe
{
    private static readonly AsyncLocal<CancellationToken> Caller = new();

    internal static async Task<HealthReport> RunAsync(HealthCheckService checks, CancellationToken token)
    {
        Caller.Value = token;
        return await checks.CheckHealthAsync(token).ConfigureAwait(false);
    }

    internal static void ThrowIfCanceled() => Caller.Value.ThrowIfCancellationRequested();
}
