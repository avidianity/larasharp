using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.Tenancy;

/// <summary>Stops an HTTP server that would answer requests, or a part of them, without looking for their tenant.</summary>
internal sealed class TenancyPreflightCheck(ScopePipeline pipeline) : IPreflightCheck
{
    public Task CheckAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        pipeline.Verify();
        return Task.CompletedTask;
    }
}
