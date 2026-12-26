using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The first two numbers of a version. A cell keeps its line, and a new line needs a new cell.</summary>
internal static partial class VersionLine
{
    /// <summary>Gets the line of a version, for example <c>1.4</c> for <c>1.4.2</c>.</summary>
    /// <exception cref="TenancyException">The version has none.</exception>
    internal static string Of(string version) =>
        Pattern().Match(version) is { Success: true, Groups: [_, var line] }
            ? line.Value
            : throw new TenancyException($"The version '{CellText.Clean(version)}' of the application has no line such as 1.4. Give the application a version such as 1.4.0.");

    /// <summary>Explains why a version cannot run in a cell, or returns null.</summary>
    /// <exception cref="TenancyException">The version has no line.</exception>
    internal static string? FindProblem(CellRow cell, string version) =>
        Of(version) is var line && line == cell.VersionLine
            ? null
            : $"Cell '{cell.Name}' has the version line {cell.VersionLine}, and version {version} belongs to the line {line}. Create a cell for the line {line}, and move the tenants to it.";

    [GeneratedRegex(@"^([0-9]+\.[0-9]+)(?:[.+-][0-9A-Za-z.+-]*)?\z")]
    private static partial Regex Pattern();
}
