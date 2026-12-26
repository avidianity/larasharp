using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>What <c>cell:create</c> knows about the new cell.</summary>
/// <param name="Name">The name of the cell.</param>
/// <param name="Url">The address of its web processes, as <see cref="CellAddress.Normalize"/> returns it.</param>
/// <param name="Server">The host and port of the server of its tenant databases, or null for the server of the central database.</param>
/// <param name="Description">What <c>cell:describe</c> printed, without the SQL of the migrations.</param>
/// <param name="UnnamedStopped">Whether the operator confirmed that no process without a cell runs.</param>
internal sealed partial record CreateCellInput(string Name, string Url, string? Server, string Description, bool UnnamedStopped)
{
    /// <summary>Checks the values without a database, and returns the version and its line. The messages repeat no value that can have a password.</summary>
    /// <exception cref="TenancyException">A value is wrong.</exception>
    internal (string Version, string Line) Check()
    {
        if (!CellName().IsMatch(Name))
            throw new TenancyException("The name of a cell has 2 to 31 lowercase letters, digits, or dashes, and starts with a letter.");
        if (Server is not null && !ServerAddress().IsMatch(Server))
            throw new TenancyException("The database server looks like east.internal:5432, as in the setting CONTROL_SERVER_<NAME>, but without a login.");
        var version = ApplicationDescription.ParseStored(Name, Description).Version;
        return (version, VersionLine.Of(version));
    }

    [GeneratedRegex(@"^[a-z][a-z0-9-]{1,30}\z")]
    private static partial Regex CellName();

    [GeneratedRegex(@"^[^\s\p{C}/@?#]+:[0-9]{1,5}\z")]
    private static partial Regex ServerAddress();
}
