namespace Larasharp.Framework.Tenancy.Tenants;

/// <summary>What the server says about the database of a new tenant.</summary>
/// <param name="IsOpen">Whether it accepts connections.</param>
/// <param name="IsHalfDropped">Whether its removal was interrupted. PostgreSQL then only accepts another removal.</param>
internal sealed record NewDatabaseState(bool IsOpen, bool IsHalfDropped);
