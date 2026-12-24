using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Tests.Support.Configuration;

public sealed class StaticMaintenanceMode(MaintenancePayload payload) : IMaintenanceMode
{
    public ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
    public ValueTask<MaintenancePayload?> CurrentAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<MaintenancePayload?>(payload);
    public Task ActivateAsync(MaintenancePayload payload, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task DeactivateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
