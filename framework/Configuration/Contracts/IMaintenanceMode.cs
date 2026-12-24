namespace Larasharp.Framework.Configuration.Contracts;

/// <summary>Reads and toggles application maintenance mode state.</summary>
public interface IMaintenanceMode
{
    ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default);
    ValueTask<MaintenancePayload?> CurrentAsync(CancellationToken cancellationToken = default);
    Task ActivateAsync(MaintenancePayload payload, CancellationToken cancellationToken = default);
    Task DeactivateAsync(CancellationToken cancellationToken = default);
}
