using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Where the requests of a cell go, and where they went before. So each run knows the way back, also after the cell changed.</summary>
/// <param name="Id">The id of the cell.</param>
/// <param name="Name">Its name.</param>
/// <param name="Version">The new version.</param>
/// <param name="Url">The address of the web processes of the new version.</param>
/// <param name="OldVersion">The version of the cell when the operator started the operation. Only a cell that never served has none.</param>
/// <param name="OldUrl">The address of the web processes of the old version.</param>
/// <param name="Description">What <c>cell:describe</c> of the new version printed, without the SQL of the migrations. The next check compares with it.</param>
internal sealed record SwitchCellInput(Guid Id, string Name, string Version, string Url, string? OldVersion, string? OldUrl, string Description)
{
    /// <summary>Gets the old processes, for the operator.</summary>
    internal string Old => $"version {OldVersion} at {OldUrl}";

    /// <summary>Checks the values that need no database. The input goes to a table, so this comes before.</summary>
    /// <exception cref="TenancyException">A value is wrong.</exception>
    internal static SwitchCellInput Create(CellRow cell, string version, string url, ApplicationDescription description)
    {
        var address = CellAddress.Normalize(url);
        if (version != description.Version)
            throw new TenancyException($"The description is of version {description.Version}, and not of version {version}. Create it with 'cell:describe' of version {version}.");
        return new SwitchCellInput(cell.Id, cell.Name, version, address, cell.Version, cell.ApiUrl, description.WriteWithoutSql());
    }

    /// <summary>Tells whether the cell already sends its requests to the new version.</summary>
    internal bool IsDoneFor(CellRow cell) => cell.Version == Version && CellAddress.IsSame(cell.ApiUrl, Url);

    /// <summary>Tells whether the cell stores this description. PostgreSQL changes the order of the fields, so the texts can differ.</summary>
    internal bool HasDescriptionOf(CellRow cell) =>
        cell.StoredDescription is { } stored && JsonNode.DeepEquals(JsonNode.Parse(stored), JsonNode.Parse(Description));

    /// <summary>Tells whether the cell is as it was before.</summary>
    internal bool IsOpenFor(CellRow cell) => cell.Version == OldVersion && CellAddress.IsSame(cell.ApiUrl, OldUrl);
}
