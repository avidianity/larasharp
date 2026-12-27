namespace Larasharp.Framework.Database;

/// <summary>Names the fallback database driver registered by a driver package when <c>DB_CONNECTION</c> is unset.</summary>
/// <param name="Name">The lowercase driver name.</param>
public sealed record DefaultDatabaseDriver(string Name);
