namespace Larasharp.Framework.Console;

internal sealed record Parameter(string Name, bool Flag, bool Multiple, bool Required, string? Default)
{
    internal static Parameter Read(string part)
    {
        if (!part.StartsWith('{', StringComparison.Ordinal) || !part.EndsWith('}', StringComparison.Ordinal))
            throw new ArgumentException(part, nameof(part));
        var option = part.StartsWith("{--", StringComparison.Ordinal);
        var pieces = part[(option ? 3 : 1)..^1].Split('=', 2);
        var array = IsArray(option, pieces);
        if (array)
            pieces[0] = pieces[0][..^1];
        var optional = pieces[0].EndsWith('?', StringComparison.Ordinal);
        var name = optional ? pieces[0][..^1] : pieces[0];
        Validate(name, part, optional && (option || pieces.Length > 1));
        return array ? new(name, false, true, !optional, null)
            : Create(name, option, optional, pieces.ElementAtOrDefault(1));
    }

    private static bool IsArray(bool option, string[] pieces) =>
        !option && pieces.Length == 1 && pieces[0].EndsWith('*', StringComparison.Ordinal);

    private static Parameter Create(string name, bool option, bool optional, string? value)
    {
        var multiple = option && value == "*";
        return new(name, option && value is null, multiple, !option && !optional && value is null,
            multiple || string.IsNullOrEmpty(value) ? null : value);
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
