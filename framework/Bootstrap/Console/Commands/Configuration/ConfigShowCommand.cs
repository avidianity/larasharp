using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("config:show {key?}", "Show environment inputs before code overrides, with secrets masked.", Boots = false)]
internal sealed class ConfigShowCommand(string root) : RuntimeCommand
{
    private static readonly Dictionary<string, string[]> SectionPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["app"] = ["APP_"],
        ["database"] = ["DB_"],
        ["db"] = ["DB_"],
        ["log"] = ["LOG_"],
        ["auth"] = ["AUTH_", "JWT_"],
    };

    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var filter = arguments.Get("key");
        var store = EnvironmentFile.Load(root);
        var options = filter?.ToUpperInvariant() switch
        {
            "APP" => store.ForDisplay(null, "app", "encryption"),
            "AUTH" => store.ForDisplay(null, "auth", "jwt"),
            "DB" => store.ForDisplay(null, "db", "database"),
            _ when string.IsNullOrWhiteSpace(filter) => store.ForDisplay(null),
            _ => store.ForDisplay(SectionPrefixes.ContainsKey(filter) ? null : filter, filter),
        };
        Definition.ConfigureOptions?.Invoke(options);
        var display = FrameworkProviders.ReadSettings(options, Definition);
        var matches = SelectEntries(options, filter);
        if (!string.IsNullOrWhiteSpace(filter) && matches.Count == 0)
            throw new InvalidDataException($"Unknown configuration key or section: {filter}");

        await output.WriteLineAsync($"File: {options.FileName}".AsMemory(), cancellationToken).ConfigureAwait(false);
        foreach (var pair in matches)
            await output.WriteLineAsync($"{pair.Key}={display(pair.Key, pair.Value)}".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static List<KeyValuePair<string, string>> SelectEntries(SettingsStore options, string? filter)
    {
        var ordered = options.Display.OrderBy(pair => pair.Key, StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(filter))
            return [.. ordered];

        if (!filter.Equals("app", StringComparison.OrdinalIgnoreCase) && !filter.Equals("auth", StringComparison.OrdinalIgnoreCase) && options.SectionDisplay(filter) is { } section)
            return [.. ordered.Where(pair => section.ContainsKey(pair.Key))];

        if (SectionPrefixes.TryGetValue(filter, out var prefixes))
            return [.. ordered.Where(pair => prefixes.Any(prefix => pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))];

        return [.. ordered.Where(pair =>
            pair.Key.Equals(filter, StringComparison.OrdinalIgnoreCase)
            || pair.Key.StartsWith(filter, StringComparison.OrdinalIgnoreCase))];
    }
}
