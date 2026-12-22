namespace Larasharp.Framework.Configuration.Contracts;

/// <summary>Reads and toggles application maintenance mode state.</summary>
public interface IMaintenanceMode
{
    bool IsActive { get; }
    MaintenancePayload? Current();
    void Activate(MaintenancePayload payload);
    void Deactivate();
}
