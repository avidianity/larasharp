namespace Larasharp.Framework.Console;

internal sealed class Command
{
    private readonly List<Parameter> arguments = [];
    private readonly List<Parameter> optionList = [];
    private readonly Dictionary<string, Parameter> options = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Parameter> shortcuts = new(StringComparer.Ordinal);

    internal Command(
        string signature,
        string description,
        Func<ConsoleContext, Task<int>> handle,
        CommandOptions? metadata = null,
        bool isolatable = false)
    {
        Signature = signature;
        Description = description;
        Handle = handle;
        Hidden = metadata?.Hidden ?? false;
        RecordsOwnTelemetry = metadata?.RecordsOwnTelemetry ?? false;
        Aliases = ValidateAliases(metadata?.Aliases);
        var (name, parts) = SignatureTokenizer.Tokenize(signature);
        Name = name;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
            AddParameter(part, Parameter.Read(part), names);
        if (isolatable && !names.Contains(CommandIsolation.OptionName))
            AddOption(CommandIsolation.CreateOption(), names);
    }

    internal string Name { get; }
    internal string Signature { get; }
    internal string Description { get; }
    internal bool Hidden { get; }
    internal bool RecordsOwnTelemetry { get; }
    internal IReadOnlyList<string> Aliases { get; }
    internal IReadOnlyList<Parameter> ArgumentsList => arguments;
    internal IReadOnlyList<Parameter> OptionsList => optionList;
    internal Func<ConsoleContext, Task<int>> Handle { get; }

    internal bool TakesValue(string token)
    {
        if (token.Contains('=', StringComparison.Ordinal))
            return false;
        if (token.StartsWith("--", StringComparison.Ordinal))
            return options.TryGetValue(token[2..], out var option) && RequiresSeparateValue(option);
        if (token.Length == 2 && token[0] == '-')
            return shortcuts.TryGetValue(token[1..], out var shortcut) && RequiresSeparateValue(shortcut);
        return false;
    }

    internal Arguments Parse(IEnumerable<string> tokens)
    {
        var list = tokens as IReadOnlyList<string> ?? [.. tokens];
        var result = new Arguments();
        var position = 0;
        var literal = false;
        for (var index = 0; index < list.Count; index++)
        {
            var token = list[index];
            if (!literal && token == "--")
                literal = true;
            else if (!literal && token.Length > 1 && token[0] == '-')
                index = ReadOption(list, index, result);
            else if (position < arguments.Count)
                position = ReadArgument(token, position, result);
            else
                throw new InvalidDataException(CommandRegistry.Message("extra"));
        }
        foreach (var parameter in arguments.Concat(optionList))
            parameter.Complete(result);
        return result;
    }

    private void AddParameter(string part, Parameter parameter, HashSet<string> names)
    {
        if (!names.Add(parameter.Name))
            throw new ArgumentException(part, nameof(part));
        if (IsOptionPart(part))
            AddOption(parameter, names, part);
        else
            AddArgument(parameter, part);
    }

    private void AddOption(Parameter parameter, HashSet<string> names, string? part = null)
    {
        names.Add(parameter.Name);
        if (parameter.Shortcut is not null && !shortcuts.TryAdd(parameter.Shortcut, parameter))
            throw new ArgumentException(part ?? parameter.Name, nameof(part));
        options.Add(parameter.Name, parameter);
        optionList.Add(parameter);
    }

    private void AddArgument(Parameter parameter, string part)
    {
        if (arguments.LastOrDefault() is { } previous
            && (previous.Multiple || (!previous.Required && parameter.Required)))
        {
            throw new ArgumentException(part, nameof(part));
        }
        arguments.Add(parameter);
    }

    private static bool IsOptionPart(string part) => part[1..^1].TrimStart().StartsWith("--", StringComparison.Ordinal);

    private static bool RequiresSeparateValue(Parameter option) => !option.Flag && !option.OptionalValue;

    private int ReadArgument(string token, int position, Arguments result)
    {
        var argument = arguments[position];
        result.Add(argument.Name, token, argument.Multiple);
        return argument.Multiple ? position : position + 1;
    }

    private int ReadOption(IReadOnlyList<string> tokens, int index, Arguments result)
    {
        var parts = tokens[index].Split('=', 2);
        var option = ResolveOption(parts[0]);
        if (option.Flag && parts.Length > 1)
            throw new InvalidDataException(CommandRegistry.Message("flag"));
        var (value, nextIndex) = ReadOptionValue(option, parts, tokens, index);
        result.Add(option.Name, value, option.Multiple);
        return nextIndex;
    }

    private Parameter ResolveOption(string key)
    {
        if (key.StartsWith("--", StringComparison.Ordinal) && options.TryGetValue(key[2..], out var longOption))
            return longOption;
        if (key.Length == 2 && key[0] == '-' && shortcuts.TryGetValue(key[1..], out var shortOption))
            return shortOption;
        throw new InvalidDataException($"{CommandRegistry.Message("option")}: {key}. Run 'help {Name}' for usage.");
    }

    private static (string Value, int NextIndex) ReadOptionValue(
        Parameter option, string[] parts, IReadOnlyList<string> tokens, int index)
    {
        if (option.Flag)
            return ("true", index);
        if (parts.Length > 1)
            return (parts[1], index);
        if (option.OptionalValue)
            return (string.Empty, index);
        var next = index + 1;
        if (next >= tokens.Count || tokens[next].StartsWith("--", StringComparison.Ordinal))
        {
            if (option.Default is not null)
                return (option.Default, index);
            throw new InvalidDataException(CommandRegistry.Message("value"));
        }
        return (tokens[next], next);
    }

    private static string[] ValidateAliases(IReadOnlyList<string>? aliases)
    {
        if (aliases is null || aliases.Count == 0)
            return [];
        var validated = new string[aliases.Count];
        for (var i = 0; i < aliases.Count; i++)
        {
            var alias = aliases[i] ?? throw new ArgumentException("Alias must not be null.", nameof(aliases));
            SignatureTokenizer.ValidateName(alias, alias);
            validated[i] = alias;
        }
        return validated;
    }
}
