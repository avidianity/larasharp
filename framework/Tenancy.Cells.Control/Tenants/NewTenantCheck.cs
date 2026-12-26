using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Tenants;

/// <summary>Finds what stops the creation of a tenant, and changes nothing.</summary>
internal sealed class NewTenantCheck(ControlDatabase central, ControlSettings settings, NewTenantDatabase database)
{
    /// <summary>Returns the first problem in a sentence for the operator, or null.</summary>
    internal async Task<string?> FindProblemAsync(NewTenantInput input, CellRow cell, CancellationToken cancellationToken) =>
        FindWrongValue(input)
        ?? FindReservedHostname(input)
        ?? FindWrongCell(cell)
        ?? await FindTakenNameAsync(input, cancellationToken).ConfigureAwait(false)
        ?? await database.FindWrongLoginAsync(cell, cancellationToken).ConfigureAwait(false);

    internal static string? FindWrongValue(NewTenantInput input)
    {
        if (!Tenant.IsValidCode(input.Code))
            return "A tenant code has 2 to 31 lowercase letters, digits, or dashes, and starts with a letter.";
        if (string.IsNullOrWhiteSpace(input.Name))
            return "The name of a tenant must not be empty.";
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(input.TimeZone, out _))
            return $"'{input.TimeZone}' is not a known time zone.";
        if (input.Hostnames.FirstOrDefault(static hostname => hostname.Contains(':', StringComparison.Ordinal)) is { } withPort)
            return $"'{withPort}' has a port. Write only the hostname, because a tenant has it on every port.";
        if (input.Hostnames.FirstOrDefault(static hostname => TenantHostname.TryNormalize(hostname) != hostname) is { } wrong)
            return $"'{wrong}' is not a valid hostname.";
        return input.Hostnames.Distinct(StringComparer.Ordinal).Count() < input.Hostnames.Count ? "The same hostname is given twice." : null;
    }

    private string? FindReservedHostname(NewTenantInput input) =>
        input.Hostnames.FirstOrDefault(settings.Tenancy.IsReservedHost) is { } reserved
            ? $"The hostname '{reserved}' is in TENANCY_SHARED_HOSTS or TENANCY_CENTRAL_HOSTS, so no tenant can have it."
            : null;

    private static string? FindWrongCell(CellRow cell) => cell switch
    {
        { Status: not CellStatus.Active } => $"Cell '{cell.Name}' is {cell.Status}, and only an active cell takes new tenants.",
        { DatabaseLogin: null } => $"Cell '{cell.Name}' has no database login.",
        _ => null,
    };

    private async Task<string?> FindTakenNameAsync(NewTenantInput input, CancellationToken cancellationToken)
    {
        var tenant = await central.Sql.FirstAsync(
            "find_tenant_with_code",
            static reader => new { Status = reader.GetString(0), Cell = reader.IsDBNull(1) ? null : reader.GetString(1), Hostnames = reader.Get<string[]>(2) },
            cancellationToken,
            ("code", input.Code)).ConfigureAwait(false);
        if (tenant is not null)
        {
            var place = tenant.Cell is null ? "without a cell" : $"in cell '{tenant.Cell}'";
            return tenant is { Status: "provisioning", Cell: not null }
                ? $"Tenant '{input.Code}' already exists {place}, and is not finished. Run this command in cell '{tenant.Cell}': {CellCommand.FinishTenant(input.Code, tenant.Hostnames)}"
                : $"Tenant '{input.Code}' already exists {place}.";
        }

        var hostname = await central.Sql.FirstAsync(
            "find_taken_hostname",
            static reader => new { Name = reader.GetString(0), Tenant = reader.GetString(1) },
            cancellationToken,
            ("hostnames", input.Hostnames.ToArray())).ConfigureAwait(false);
        return hostname is null ? null : $"The hostname '{hostname.Name}' already belongs to tenant '{hostname.Tenant}'.";
    }
}
