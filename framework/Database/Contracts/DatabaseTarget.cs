using Larasharp.Framework.Support;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>Names another database, such as the database of a tenant. A value that is null comes from the central connection.</summary>
/// <param name="Database">The name of the database.</param>
/// <param name="Host">The host of its server.</param>
/// <param name="Port">The port of its server.</param>
/// <param name="Username">The login.</param>
/// <param name="Password">The password of the login.</param>
/// <param name="MaxPoolSize">The largest number of open connections.</param>
public sealed record DatabaseTarget(
    string Database,
    string? Host = null,
    int? Port = null,
    string? Username = null,
    Secret? Password = null,
    int? MaxPoolSize = null);
