using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>What <c>cell:create</c> knows about the new cell.</summary>
/// <param name="Name">The name of the cell.</param>
/// <param name="Url">The address of its web processes.</param>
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
        var isAddress = Uri.TryCreate(Url, UriKind.Absolute, out var address)
            && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
            && address.UserInfo.Length == 0
            && !UnsafeInUrl().IsMatch(Url);
        if (!isAddress)
            throw new TenancyException("The address of a cell looks like http://cell-a.internal:8080. It has no login, query, fragment or space.");
        if (Server is not null && !ServerAddress().IsMatch(Server))
            throw new TenancyException("The database server looks like east.internal:5432, as in the setting CONTROL_SERVER_<NAME>, but without a login.");
        var version = ApplicationDescription.ParseStored(Name, Description).Version;
        return VersionLine().Match(version) is { Success: true, Groups: [_, var line] }
            ? (version, line.Value)
            : throw new TenancyException($"The version '{CellText.Clean(version)}' of the application has no line such as 1.4. Give the application a version such as 1.4.0.");
    }

    [GeneratedRegex(@"^[a-z][a-z0-9-]{1,30}\z")]
    private static partial Regex CellName();

    [GeneratedRegex(@"[\s\p{C}?#]")]
    private static partial Regex UnsafeInUrl();

    [GeneratedRegex(@"^[^\s\p{C}/@?#]+:[0-9]{1,5}\z")]
    private static partial Regex ServerAddress();

    [GeneratedRegex(@"^([0-9]+\.[0-9]+)(?:[.+-][0-9A-Za-z.+-]*)?\z")]
    private static partial Regex VersionLine();
}
