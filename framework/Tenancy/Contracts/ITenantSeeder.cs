using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Tenancy.Contracts;

/// <summary>Seeds the database of one tenant. The central <c>db:seed</c> command ignores these classes.</summary>
public interface ITenantSeeder
{
    /// <summary>Adds rows with the given connection, inside the transaction that the command opened.</summary>
    Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
}
