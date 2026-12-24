namespace Larasharp.Framework.Testing;

/// <summary>The tenant that an action of <see cref="TenantLeak"/> works for.</summary>
/// <param name="Code">The code of the tenant.</param>
/// <param name="Marker">A random text of letters and digits. Send it as data, and <see cref="TenantLeak"/> looks for it in the other tenant.</param>
public sealed record TenantProbe(string Code, string Marker);
