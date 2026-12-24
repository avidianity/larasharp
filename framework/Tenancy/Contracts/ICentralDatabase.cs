using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Tenancy.Contracts;

/// <summary>Provides explicit access to the central database connection regardless of the active tenant.</summary>
public interface ICentralDatabase
{
    /// <summary>Gets the central database connection.</summary>
    IDatabaseConnection Connection { get; }
}
