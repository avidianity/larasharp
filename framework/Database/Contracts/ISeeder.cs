namespace Larasharp.Framework.Database.Contracts;

/// <summary>Populates a database with fixture or reference data.</summary>
public interface ISeeder
{
    Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
}
