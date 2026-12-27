namespace Larasharp.Framework.Database;

/// <summary>Declares when a package requires a configured central database at startup.</summary>
/// <param name="IsRequired">Returns true when the package needs the central database for the active configuration.</param>
public sealed record DatabaseRequirement(Func<IServiceProvider, bool> IsRequired);
