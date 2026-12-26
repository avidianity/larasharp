namespace Larasharp.Framework.Tenancy.Tenants;

/// <summary>The input of the action <c>tenant.create</c>.</summary>
/// <param name="Cell">The name of the cell that will serve the tenant.</param>
/// <param name="Code">The permanent short name.</param>
/// <param name="Name">The display name.</param>
/// <param name="TimeZone">The IANA time zone.</param>
/// <param name="Hostnames">The hostnames, with the one for links first.</param>
internal sealed record NewTenantInput(string Cell, string Code, string Name, string TimeZone, IReadOnlyList<string> Hostnames);
