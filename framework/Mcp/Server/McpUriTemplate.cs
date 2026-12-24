using System.Text;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Matches resource URIs. Supports simple <c>{name}</c> variables that each fill one path segment or less.</summary>
internal sealed partial class McpUriTemplate
{
    private readonly Regex? pattern;
    private readonly string[] names;

    public McpUriTemplate(McpEntry<McpResourceAttribute> entry)
    {
        Entry = entry;
        var variables = Variable().Matches(entry.Key);
        names = [.. variables.Select(match => match.Groups[1].Value)];
        var literal = Variable().Replace(entry.Key, string.Empty);
        if (literal.AsSpan().ContainsAny('{', '}') || names.Distinct(StringComparer.Ordinal).Count() != names.Length)
            throw new InvalidOperationException($"The resource URI '{entry.Key}' may only use distinct {{name}} variables.");
        if (!Uri.TryCreate(Variable().Replace(entry.Key, "x"), UriKind.Absolute, out _))
            throw new InvalidOperationException($"The resource URI '{entry.Key}' must be absolute, such as orders://orders/{{number}}.");
        LiteralLength = literal.Length;
        pattern = names.Length == 0 ? null : Compile(entry.Key, variables);
    }

    public McpEntry<McpResourceAttribute> Entry { get; }

    /// <summary>Gets how many characters are not part of a variable. More of them make a template more specific.</summary>
    public int LiteralLength { get; }

    public bool IsTemplate => pattern is not null;

    /// <summary>Returns the decoded variables, or null when the URI does not match.</summary>
    public IReadOnlyDictionary<string, string>? Match(string uri)
    {
        if (pattern is null)
            return string.Equals(uri, Entry.Key, StringComparison.Ordinal) ? new Dictionary<string, string>() : null;
        var match = pattern.Match(uri);
        return match.Success
            ? names.Select((name, index) => (name, Value: Uri.UnescapeDataString(match.Groups[index + 1].Value)))
                .ToDictionary(item => item.name, item => item.Value, StringComparer.Ordinal)
            : null;
    }

    private static Regex Compile(string template, MatchCollection variables)
    {
        var text = new StringBuilder(@"\A");
        var position = 0;
        foreach (Match variable in variables)
        {
            text.Append(Regex.Escape(template[position..variable.Index])).Append("([^/?#]+)");
            position = variable.Index + variable.Length;
        }

        text.Append(Regex.Escape(template[position..])).Append(@"\z");
        return new Regex(text.ToString(), RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    }

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex Variable();
}
