namespace Larasharp.Framework.Console;

internal sealed record Parameter(
    string Name,
    string? Shortcut,
    bool Flag,
    bool Multiple,
    bool Required,
    string? Default,
    string? Description = null,
    bool OptionalValue = false)
{
    internal static Parameter Read(string part)
    {
        if (part.Length < 3 || part[0] != '{' || part[^1] != '}')
            throw new ArgumentException(part, nameof(part));
        var (spec, description) = SplitDescription(part[1..^1]);
        var option = spec.StartsWith("--", StringComparison.Ordinal);
        var pieces = (option ? spec[2..] : spec).Split('=', 2);
        var (shortcut, rawName) = SplitShortcut(option, pieces[0], part);
        return Build(part, option, shortcut, rawName, pieces, description);
    }

    private static Parameter Build(
        string part, bool option, string? shortcut, string rawName, string[] pieces, string? description)
    {
        var array = !option && pieces.Length == 1 && rawName.EndsWith('*', StringComparison.Ordinal);
        var trimmed = array ? rawName[..^1] : rawName;
        var optional = trimmed.EndsWith('?', StringComparison.Ordinal);
        var name = optional ? trimmed[..^1] : trimmed;
        Validate(name, part, optional && (option || pieces.Length > 1));
        return array
            ? new(name, null, false, true, !optional, null, description)
            : Create(name, shortcut, option, optional, pieces.ElementAtOrDefault(1), description);
    }

    private static (string Spec, string? Description) SplitDescription(string inner)
    {
        var separator = inner.IndexOf(" : ", StringComparison.Ordinal);
        if (separator < 0)
            return (inner.Trim(), null);
        var description = inner[(separator + 3)..].Trim();
        return (inner[..separator].Trim(), description.Length > 0 ? description : null);
    }

    private static (string? Shortcut, string Name) SplitShortcut(bool option, string token, string part)
    {
        if (!option)
            return (null, token);
        var pipe = token.IndexOf('|', StringComparison.Ordinal);
        if (pipe < 0)
            return (null, token);
        var shortcut = token[..pipe];
        var name = token[(pipe + 1)..];
        if (shortcut.Length != 1 || !char.IsAsciiLetterOrDigit(shortcut[0]) || shortcut == "h")
            throw new ArgumentException(part, nameof(part));
        return (shortcut, name);
    }

    private static Parameter Create(string name, string? shortcut, bool option, bool optional, string? value, string? description)
    {
        var multiple = option && value == "*";
        var flag = option && value is null;
        var required = !option && !optional && value is null;
        var defaultValue = multiple || string.IsNullOrEmpty(value) ? null : value;
        return new(name, shortcut, flag, multiple, required, defaultValue, description);
    }

    private static void Validate(string name, string part, bool invalidOptional)
    {
        if (invalidOptional || name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new ArgumentException(part, nameof(part));
    }

    internal void Complete(Arguments result)
    {
        if (result.Has(Name))
            return;
        if (Required)
            throw new InvalidDataException($"{CommandRegistry.Message("missing")}: {Name}");
        if (Default is not null)
            result.Add(Name, Default);
    }
}
