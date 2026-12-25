using System.Text.RegularExpressions;

namespace Larasharp.Tests.Support.Tenancy;

/// <summary>Reads the keys that <c>tenant:key</c> prints, as an operator does.</summary>
internal static partial class TenantKeyOutput
{
    internal static string[] Read(string output) => [.. Pattern().Matches(output).Select(static match => match.Value)];

    /// <summary>Creates the first key of a tenant for a purpose.</summary>
    internal static async Task<string> CreateAsync(TenancyWorkspace workspace, string code, string purpose)
    {
        var output = await workspace.RunAsync("tenant:key", code, "--create=" + purpose).ConfigureAwait(false);
        return Read(output.Split('\n').Single(line => line.Contains(purpose, StringComparison.Ordinal))).Single();
    }

    [GeneratedRegex("tk_[0-9a-f]{40}")]
    private static partial Regex Pattern();
}
