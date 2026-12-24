using System.Text.RegularExpressions;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Checks the names of servers, tools, and prompts against the characters the protocol recommends.</summary>
internal static partial class McpNames
{
    public static void Check(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!Allowed().IsMatch(name))
            throw new ArgumentException($"The MCP name '{name}' must have 1 to 128 letters, digits, underscores, hyphens, or dots.", nameof(name));
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_.-]{1,128}\z")]
    private static partial Regex Allowed();
}
