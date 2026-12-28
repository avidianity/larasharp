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
        var options = EnvironmentFile.Load(root, builder =>
        {
            builder.SelectSection = section => string.IsNullOrWhiteSpace(filter) || MatchesSection(section, filter);
            if (!string.IsNullOrWhiteSpace(filter) && !SectionPrefixes.ContainsKey(filter))
                builder.SelectKeys(filter);
            Definition.ConfigureOptions?.Invoke(builder);
        });
        var catalog = FrameworkProviders.ReadSettings(options, Definition);
        var matches = SelectEntries(options, filter);
        if (!string.IsNullOrWhiteSpace(filter) && matches.Count == 0)
            throw new InvalidDataException($"Unknown configuration key or section: {filter}");

        await output.WriteLineAsync($"File: {options.FileName}".AsMemory(), cancellationToken).ConfigureAwait(false);
        foreach (var pair in matches)
            await output.WriteLineAsync($"{pair.Key}={catalog.MaskDisplay(pair.Key, pair.Value)}".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static bool MatchesSection(string section, string filter) =>
        section.Equals(filter, StringComparison.OrdinalIgnoreCase)
        || (filter.Equals("app", StringComparison.OrdinalIgnoreCase) && section == "encryption")
        || section.StartsWith(filter + ".", StringComparison.OrdinalIgnoreCase)
        || (filter.Equals("db", StringComparison.OrdinalIgnoreCase)
            && (section.Equals("database", StringComparison.OrdinalIgnoreCase) || section.StartsWith("database.", StringComparison.OrdinalIgnoreCase)))
        || (filter.Equals("auth", StringComparison.OrdinalIgnoreCase) && section == "jwt");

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
