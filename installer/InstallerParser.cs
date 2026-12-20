namespace Larasharp.Installer;

internal static class InstallerParser
{
    internal enum CommandKind
    {
        Help,
        Version,
        New,
    }

    internal sealed record ParseResult(CommandKind Kind, InstallerOptions Options);

    public static ParseResult Parse(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            return new(CommandKind.Help, new());
        if (args[0] is "-V" or "--version")
            return new(CommandKind.Version, new());
        if (!string.Equals(args[0], "new", StringComparison.Ordinal))
            throw new InvalidDataException($"Unknown command '{args[0]}'. Run 'larasharp --help' for usage.");

        return ParseNew(args[1..]);
    }

    private static ParseResult ParseNew(string[] tokens)
    {
        var options = new InstallerOptions();
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token is "-h" or "--help")
                return new(CommandKind.Help, options);
            if (token.Length > 0 && token[0] == '-')
                options = ApplyFlag(options, tokens, ref i);
            else if (string.IsNullOrEmpty(options.Target))
                options = options with { Target = token };
            else
                throw new InvalidDataException($"Unexpected argument '{token}'.");
        }
        return new(CommandKind.New, options);
    }

    private static readonly Dictionary<string, Func<InstallerOptions, InstallerOptions>> Switches = new(StringComparer.Ordinal)
    {
        ["-f"] = options => options with { Force = true },
        ["--force"] = options => options with { Force = true },
        ["-n"] = options => options with { NoInteraction = true },
        ["--no-interaction"] = options => options with { NoInteraction = true },
        ["--no-install"] = options => options with { NoInstall = true },
        ["--git"] = options => options with { InitializeGit = true, GitSpecified = true },
    };

    private static readonly Dictionary<string, Func<InstallerOptions, string, InstallerOptions>> ValueOptions = new(StringComparer.Ordinal)
    {
        ["--database"] = (options, value) => options with { Database = InstallerOptions.ValidateChoice("database", value, InstallerOptions.Databases), DatabaseSpecified = true },
        ["--db"] = (options, value) => options with { Database = InstallerOptions.ValidateChoice("database", value, InstallerOptions.Databases), DatabaseSpecified = true },
        ["--cache"] = (options, value) => options with { Cache = InstallerOptions.ValidateChoice("cache", value, InstallerOptions.Caches), CacheSpecified = true },
        ["--queue"] = (options, value) => options with { Queue = InstallerOptions.ValidateChoice("queue", value, InstallerOptions.Queues), QueueSpecified = true },
        ["--mail"] = (options, value) => options with { Mail = InstallerOptions.ValidateChoice("mail", value, InstallerOptions.Mailers), MailSpecified = true },
        ["--branch"] = (options, value) => options with { Branch = RequireNonEmpty("--branch", value) },
        ["--framework-version"] = (options, value) => options with { FrameworkVersion = RequireNonEmpty("--framework-version", value) },
        ["--source"] = (options, value) => options with { Source = RequireNonEmpty("--source", value) },
    };

    private static InstallerOptions ApplyFlag(InstallerOptions options, string[] tokens, ref int index)
    {
        var token = tokens[index];
        var eq = token.IndexOf('=', StringComparison.Ordinal);
        var key = eq >= 0 ? token[..eq] : token;
        if (eq < 0 && Switches.TryGetValue(key, out var toggle))
            return toggle(options);
        if (ValueOptions.TryGetValue(key, out var apply))
            return apply(options, NextValue(tokens, eq, key, ref index));
        throw new InvalidDataException($"Unknown option '{key}'.");
    }

    private static string NextValue(string[] tokens, int eq, string key, ref int index)
    {
        if (eq >= 0)
            return tokens[index][(eq + 1)..];
        if (index + 1 >= tokens.Length)
            throw new InvalidDataException($"Option '{key}' requires a value.");
        return tokens[++index];
    }

    private static string RequireNonEmpty(string flag, string value) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidDataException($"Option '{flag}' must not be empty.") : value.Trim();

    public static async Task<InstallerOptions> PromptMissingAsync(
        InstallerOptions options, TextReader input, TextWriter output, bool interactive)
    {
        if (!interactive || options.NoInteraction)
        {
            if (string.IsNullOrWhiteSpace(options.Target))
                throw new InvalidDataException("Missing project name. Usage: larasharp new <name> [options]");
            return options;
        }

        if (string.IsNullOrWhiteSpace(options.Target))
            options = options with { Target = await PromptTextAsync("What is the name of your project?", input, output).ConfigureAwait(false) };
        if (!options.DatabaseSpecified)
            options = options with { Database = await PromptChoiceAsync("Which database will your application use?", InstallerOptions.Databases, options.Database, input, output).ConfigureAwait(false) };
        if (!options.CacheSpecified)
            options = options with { Cache = await PromptChoiceAsync("Which cache store will your application use?", InstallerOptions.Caches, options.Cache, input, output).ConfigureAwait(false) };
        if (!options.QueueSpecified)
            options = options with { Queue = await PromptChoiceAsync("Which queue connection will your application use?", InstallerOptions.Queues, options.Queue, input, output).ConfigureAwait(false) };
        if (!options.MailSpecified)
            options = options with { Mail = await PromptChoiceAsync("Which mailer will your application use?", InstallerOptions.Mailers, options.Mail, input, output).ConfigureAwait(false) };
        if (!options.GitSpecified)
            options = options with { InitializeGit = await PromptYesNoAsync("Would you like to initialize a Git repository?", false, input, output).ConfigureAwait(false) };
        return options;
    }

    private static async Task<string> PromptTextAsync(string question, TextReader input, TextWriter output)
    {
        await output.WriteAsync($"{question} ").ConfigureAwait(false);
        var answer = (await input.ReadLineAsync().ConfigureAwait(false))?.Trim();
        return string.IsNullOrWhiteSpace(answer)
            ? throw new InvalidDataException("Project name must not be empty.")
            : answer;
    }

    private static async Task<string> PromptChoiceAsync(string question, string[] choices, string fallback, TextReader input, TextWriter output)
    {
        await output.WriteAsync($"{question} [{string.Join("/", choices)}] (default: {fallback}): ").ConfigureAwait(false);
        var answer = (await input.ReadLineAsync().ConfigureAwait(false))?.Trim();
        return string.IsNullOrEmpty(answer) ? fallback : InstallerOptions.ValidateChoice("choice", answer, choices);
    }

    private static async Task<bool> PromptYesNoAsync(string question, bool fallback, TextReader input, TextWriter output)
    {
        await output.WriteAsync($"{question} (yes/no) [{(fallback ? "yes" : "no")}]: ").ConfigureAwait(false);
        var answer = (await input.ReadLineAsync().ConfigureAwait(false))?.Trim();
        if (string.IsNullOrEmpty(answer))
            return fallback;
        if (answer.Equals("y", StringComparison.OrdinalIgnoreCase) || answer.Equals("yes", StringComparison.OrdinalIgnoreCase))
            return true;
        if (answer.Equals("n", StringComparison.OrdinalIgnoreCase) || answer.Equals("no", StringComparison.OrdinalIgnoreCase))
            return false;
        throw new InvalidDataException($"Invalid answer '{answer}'. Enter yes or no.");
    }
}
