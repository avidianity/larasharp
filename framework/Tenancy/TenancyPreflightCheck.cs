using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Tenancy.Middleware;

namespace Larasharp.Framework.Tenancy;

/// <summary>Stops an HTTP server that would answer requests without looking for their tenant.</summary>
internal sealed class TenancyPreflightCheck(TenancyPipeline pipeline) : IPreflightCheck
{
    public Task CheckAsync(IServiceProvider services, CancellationToken cancellationToken) => pipeline.IsAdded
        ? Task.CompletedTask
        : throw new InvalidOperationException(
            "The tenancy package is registered, but its middleware is missing. Call 'pipeline.UseTenancy();' first in 'WithMiddleware' of bootstrap/Application.cs.");
}
