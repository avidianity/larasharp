namespace Larasharp.Framework.Console;

internal sealed class Command
{
    private readonly List<Parameter> arguments = [];
    private readonly Dictionary<string, Parameter> options = new(StringComparer.Ordinal);

    internal Command(string signature, string description, Func<Arguments, TextWriter, Task> handle)
    {
        Signature = signature;
        Description = description;
        Handle = handle;
        var parts = signature.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Name = parts.First();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts.Skip(1))
        {
            var parameter = Parameter.Read(part);
            if (!names.Add(parameter.Name))
                throw new ArgumentException(part, nameof(signature));
            if (part.StartsWith("{--", StringComparison.Ordinal))
                options.Add(parameter.Name, parameter);
            else if (arguments.LastOrDefault() is { } previous &&
                (previous.Multiple || (!previous.Required && parameter.Required)))
                throw new ArgumentException(part, nameof(signature));
            else
                arguments.Add(parameter);
        }
    }

    internal string Name { get; }
    internal string Signature { get; }
    internal string Description { get; }
    internal Func<Arguments, TextWriter, Task> Handle { get; }

    internal bool TakesValue(string token) =>
        token.StartsWith("--", StringComparison.Ordinal)
        && !token.Contains('=', StringComparison.Ordinal)
        && options.TryGetValue(token[2..], out var option)
        && !option.Flag;

    internal Arguments Parse(IEnumerable<string> tokens)
    {
        var result = new Arguments();
        var position = 0;
        var literal = false;
        using var iterator = tokens.GetEnumerator();
        while (iterator.MoveNext())
        {
            var token = iterator.Current;
            if (!literal && token == "--")
                literal = true;
            else if (!literal && token.StartsWith('-', StringComparison.Ordinal) && token.Length > 1)
                ReadOption(iterator, result);
            else if (position < arguments.Count)
            {
                var argument = arguments[position];
                result.Add(argument.Name, token, argument.Multiple);
                if (!argument.Multiple)
                    position++;
            }
            else
                throw new InvalidDataException(CommandRegistry.Message("extra"));
        }
        foreach (var parameter in arguments.Concat(options.Values))
            parameter.Complete(result);
        return result;
    }

    private void ReadOption(IEnumerator<string> iterator, Arguments result)
    {
        var parts = iterator.Current.Split('=', 2);
        if (!parts[0].StartsWith("--", StringComparison.Ordinal) || !options.TryGetValue(parts[0][2..], out var option))
            throw new InvalidDataException(CommandRegistry.Message("option"));
        if (option.Flag && parts.Length > 1)
            throw new InvalidDataException(CommandRegistry.Message("flag"));
        var value = option.Flag ? "true" : parts.ElementAtOrDefault(1) ?? NextValue(iterator);
        result.Add(option.Name, value, option.Multiple);
    }

    private static string NextValue(IEnumerator<string> iterator)
    {
        if (!iterator.MoveNext() || iterator.Current.StartsWith("--", StringComparison.Ordinal))
            throw new InvalidDataException(CommandRegistry.Message("value"));
        return iterator.Current;
    }
}
