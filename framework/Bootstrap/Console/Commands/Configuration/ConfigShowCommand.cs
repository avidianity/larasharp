using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("config:show {key?}", "Show configuration with secrets masked.", Boots = false)]
internal sealed class ConfigShowCommand(string root) : RuntimeCommand
{
    private static readonly Dictionary<string, string[]> SectionPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["app"] = ["APP_"],
        ["database"] = ["DB_"],
        ["db"] = ["DB_"],
        ["cache"] = ["CACHE_", "REDIS_"],
        ["queue"] = ["QUEUE_"],
        ["log"] = ["LOG_"],
        ["rate_limits"] = ["RATE_LIMIT_"],
        ["auth"] = ["AUTH_", "JWT_"],
        ["hashing"] = ["HASH_", "BCRYPT_", "ARGON_"],
    };

    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var filter = arguments.Get("key");
        var options = EnvironmentFile.Load(root, builder =>
        {
            builder.Settings.SelectSection = section => string.IsNullOrWhiteSpace(filter) || MatchesSection(section, filter);
            if (!string.IsNullOrWhiteSpace(filter) && !SectionPrefixes.ContainsKey(filter))
                builder.Settings.SelectKeys(filter);
            Definition.ConfigureOptions?.Invoke(builder);
        });
        FrameworkProviders.ReadSettings(options, Definition);
        var matches = SelectEntries(options, filter);
        if (!string.IsNullOrWhiteSpace(filter) && matches.Count == 0)
            throw new InvalidDataException($"Unknown configuration key or section: {filter}");

        await output.WriteLineAsync($"File: {options.FileName}".AsMemory(), cancellationToken).ConfigureAwait(false);
        foreach (var pair in matches)
            await output.WriteLineAsync($"{pair.Key}={pair.Value}".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static bool MatchesSection(string section, string filter) =>
        section.Equals(filter, StringComparison.OrdinalIgnoreCase)
        || section.StartsWith(filter + ".", StringComparison.OrdinalIgnoreCase)
        || (filter.Equals("db", StringComparison.OrdinalIgnoreCase)
            && (section.Equals("database", StringComparison.OrdinalIgnoreCase) || section.StartsWith("database.", StringComparison.OrdinalIgnoreCase)))
        || (filter.Equals("auth", StringComparison.OrdinalIgnoreCase) && section == "jwt");

    private static List<KeyValuePair<string, string>> SelectEntries(ApplicationOptions options, string? filter)
    {
        var ordered = options.Display.OrderBy(pair => pair.Key, StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(filter))
            return [.. ordered];

        if (!filter.Equals("auth", StringComparison.OrdinalIgnoreCase) && options.Settings.Display(filter) is { } section)
            return [.. ordered.Where(pair => section.ContainsKey(pair.Key))];

        if (SectionPrefixes.TryGetValue(filter, out var prefixes))
            return [.. ordered.Where(pair => prefixes.Any(prefix => pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))];

        return [.. ordered.Where(pair =>
            pair.Key.Equals(filter, StringComparison.OrdinalIgnoreCase)
            || pair.Key.StartsWith(filter, StringComparison.OrdinalIgnoreCase))];
    }
}
