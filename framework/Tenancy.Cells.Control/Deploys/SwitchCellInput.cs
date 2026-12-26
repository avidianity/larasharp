using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Where the requests of a cell go. It has nothing about the old version, so the same command always continues the same operation.</summary>
/// <param name="Id">The id of the cell.</param>
/// <param name="Name">Its name.</param>
/// <param name="Version">The new version.</param>
/// <param name="Url">The address of the web processes of the new version.</param>
/// <param name="Description">What <c>cell:describe</c> of the new version printed, without the SQL of the migrations. The next check compares with it.</param>
internal sealed record SwitchCellInput(Guid Id, string Name, string Version, string Url, string Description)
{
    /// <summary>Checks the values that need no database. The input goes to a table, so this comes before.</summary>
    /// <param name="described">The version in the description.</param>
    /// <exception cref="TenancyException">A value is wrong.</exception>
    internal void Check(string described)
    {
        CellAddress.Check(Url);
        if (Version != described)
            throw new TenancyException($"The description is of version {described}, and not of version {Version}. Create it with 'cell:describe' of version {Version}.");
    }
}
