using System.Text.Json;

namespace Larasharp.Framework.Console;

internal static class CommandHelpFormatter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal static async Task WriteHelpAsync(Command command, TextWriter output)
    {
        await output.WriteLineAsync($"{command.Signature}    {command.Description}").ConfigureAwait(false);
        if (command.Aliases.Count > 0)
            await output.WriteLineAsync($"Aliases: {string.Join(", ", command.Aliases)}").ConfigureAwait(false);
        if (command.ArgumentsList.Count > 0)
            await WriteArgumentsAsync(command.ArgumentsList, output).ConfigureAwait(false);
        if (command.OptionsList.Count > 0)
            await WriteOptionsAsync(command.OptionsList, output).ConfigureAwait(false);
    }

    internal static async Task WriteListAsync(
        IEnumerable<Command> commands, string? namespaceFilter, bool json, TextWriter output)
    {
        var visible = FilterCommands(commands, namespaceFilter);
        if (json)
        {
            await WriteJsonListAsync(visible, output).ConfigureAwait(false);
            return;
        }
        await WriteGroupedListAsync(visible, output).ConfigureAwait(false);
    }

    private static List<Command> FilterCommands(IEnumerable<Command> commands, string? namespaceFilter)
    {
        var visible = commands.Where(command => !command.Hidden);
        if (string.IsNullOrWhiteSpace(namespaceFilter))
            return [.. visible];
        var filter = namespaceFilter.Trim();
        var prefix = filter + ":";
        var matched = visible
            .Where(command => string.Equals(command.Name, filter, StringComparison.Ordinal)
                || command.Name.StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
        if (matched.Count == 0)
            throw new InvalidDataException($"No commands defined in the \"{filter}\" namespace.");
        return matched;
    }

    private static Task WriteJsonListAsync(List<Command> commands, TextWriter output)
    {
        var entries = commands.Select(command => new
        {
            name = command.Name,
            description = command.Description,
            signature = command.Signature,
            aliases = command.Aliases,
        });
        return output.WriteLineAsync(JsonSerializer.Serialize(entries, JsonOptions));
    }

    private static async Task WriteGroupedListAsync(List<Command> commands, TextWriter output)
    {
        var groups = commands
            .GroupBy(NamespaceOf, StringComparer.Ordinal)
            .OrderBy(group => group.Key.Length > 0 ? 1 : 0)
            .ThenBy(group => group.Key, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            if (group.Key.Length > 0)
                await output.WriteLineAsync(group.Key).ConfigureAwait(false);
            var indent = group.Key.Length > 0 ? "  " : string.Empty;
            foreach (var command in group)
                await output.WriteLineAsync($"{indent}{command.Name}    {command.Description}").ConfigureAwait(false);
        }
    }

    private static string NamespaceOf(Command command)
    {
        var colon = command.Name.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? command.Name[..colon] : string.Empty;
    }

    private static async Task WriteArgumentsAsync(IReadOnlyList<Parameter> arguments, TextWriter output)
    {
        await output.WriteLineAsync("Arguments:").ConfigureAwait(false);
        foreach (var argument in arguments)
        {
            var meta = FormatArgumentMeta(argument);
            var line = argument.Description is { Length: > 0 } description
                ? $"  {argument.Name}    {description} {meta}"
                : $"  {argument.Name}    {meta}";
            await output.WriteLineAsync(line).ConfigureAwait(false);
        }
    }

    private static async Task WriteOptionsAsync(IReadOnlyList<Parameter> options, TextWriter output)
    {
        await output.WriteLineAsync("Options:").ConfigureAwait(false);
        foreach (var option in options)
        {
            var label = FormatOptionLabel(option);
            var meta = FormatOptionMeta(option);
            var suffix = JoinParts(option.Description, meta);
            var line = suffix.Length > 0 ? $"  {label}    {suffix}" : $"  {label}";
            await output.WriteLineAsync(line).ConfigureAwait(false);
        }
    }

    private static string FormatArgumentMeta(Parameter argument)
    {
        if (argument.Default is not null)
            return $"(default: {argument.Default})";
        if (argument.Multiple)
            return argument.Required ? "(required, multiple)" : "(optional, multiple)";
        return argument.Required ? "(required)" : "(optional)";
    }

    private static string FormatOptionLabel(Parameter option)
    {
        var prefix = option.Shortcut is null ? string.Empty : $"-{option.Shortcut}, ";
        var valueSuffix = option.Flag ? string.Empty
            : option.OptionalValue ? "[=VALUE]"
            : "=VALUE";
        return $"{prefix}--{option.Name}{valueSuffix}";
    }

    private static string FormatOptionMeta(Parameter option)
    {
        if (option.Default is not null)
            return $"(default: {option.Default})";
        return option.Multiple ? "(multiple)" : string.Empty;
    }

    private static string JoinParts(string? first, string second) =>
        first is { Length: > 0 } && second.Length > 0 ? $"{first} {second}"
        : first is { Length: > 0 } ? first
        : second;
}
