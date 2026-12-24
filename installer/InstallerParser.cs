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

    private sealed record SwitchOption(string CanonicalName, Func<InstallerOptions, InstallerOptions> Apply);
    private sealed record ValueOption(string CanonicalName, Func<InstallerOptions, string, InstallerOptions> Apply);

    private static readonly Dictionary<string, SwitchOption> Switches = new(StringComparer.Ordinal)
    {
        ["-f"] = new("force", options => options with { Force = true }),
        ["--force"] = new("force", options => options with { Force = true }),
        ["-n"] = new("no-interaction", options => options with { NoInteraction = true }),
        ["--no-interaction"] = new("no-interaction", options => options with { NoInteraction = true }),
        ["--no-install"] = new("no-install", options => options with { NoInstall = true }),
        ["--git"] = new("git", options => options with { InitializeGit = true, GitSpecified = true }),
    };

    private static ValueOption Choice(string name, string[] allowed, Func<InstallerOptions, string, InstallerOptions> set) =>
        new(name, (options, value) => set(options, InstallerOptions.ValidateChoice(name, value, allowed)));

    private static readonly Dictionary<string, ValueOption> ValueOptions = new(StringComparer.Ordinal)
    {
        ["--database"] = Choice("database", InstallerOptions.Databases, (options, value) => options with { Database = value, DatabaseSpecified = true }),
        ["--db"] = Choice("database", InstallerOptions.Databases, (options, value) => options with { Database = value, DatabaseSpecified = true }),
        ["--cache"] = Choice("cache", InstallerOptions.Caches, (options, value) => options with { Cache = value, CacheSpecified = true }),
        ["--queue"] = Choice("queue", InstallerOptions.Queues, (options, value) => options with { Queue = value, QueueSpecified = true }),
        ["--mail"] = Choice("mail", InstallerOptions.Mailers, (options, value) => options with { Mail = value, MailSpecified = true }),
        ["--branch"] = new("branch", (options, value) => options with { Branch = InstallerValidator.ValidateBranch(value) }),
        ["--framework-version"] = new("framework-version", (options, value) => options with { FrameworkVersion = InstallerValidator.ValidateFrameworkVersion(value) }),
        ["--source"] = new("source", (options, value) => options with { Source = InstallerValidator.ValidateSource(value) }),
    };

    public static ParseResult Parse(string[] args)
    {
        if (args.Length == 0)
            return new(CommandKind.Help, new());
        if (args[0] is "-h" or "--help")
            return ValidateNoExtraArgs(args, CommandKind.Help);
        if (string.Equals(args[0], "help", StringComparison.Ordinal))
            return ParseHelp(args);
        if (args[0] is "-V" or "--version")
            return ValidateNoExtraArgs(args, CommandKind.Version);
        if (!string.Equals(args[0], "new", StringComparison.Ordinal))
            throw new InvalidDataException($"Unknown command '{args[0]}'. Run 'larasharp --help' for usage.");

        return ParseNew(args[1..]);
    }

    private static ParseResult ValidateNoExtraArgs(string[] args, CommandKind kind)
    {
        if (args.Length > 1)
            throw new InvalidDataException($"Unexpected argument '{args[1]}'.");
        return new(kind, new());
    }

    private static ParseResult ParseHelp(string[] args)
    {
        if (args.Length == 1)
            return new(CommandKind.Help, new());
        if (!string.Equals(args[1], "new", StringComparison.Ordinal))
            throw new InvalidDataException($"Unknown command '{args[1]}'. Run 'larasharp --help' for usage.");
        if (args.Length > 2)
            throw new InvalidDataException($"Unexpected argument '{args[2]}'.");
        return new(CommandKind.Help, new());
    }

    private static ParseResult ParseNew(string[] tokens)
    {
        var options = new InstallerOptions();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var targetSpecified = false;
        var endOfOptions = false;
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (!endOfOptions && token is "-h" or "--help")
                return new(CommandKind.Help, options);
            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
                continue;
            }
            options = !endOfOptions && token.StartsWith('-', StringComparison.Ordinal)
                ? ApplyFlag(options, tokens, seen, ref i)
                : ApplyTarget(options, token, ref targetSpecified);
        }
        InstallerValidator.ValidateCompatibility(options);
        return new(CommandKind.New, options);
    }

    private static InstallerOptions ApplyTarget(InstallerOptions options, string token, ref bool targetSpecified)
    {
        if (targetSpecified)
            throw new InvalidDataException($"Unexpected argument '{token}'.");
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidDataException("Project name must not be empty.");
        targetSpecified = true;
        return options with { Target = token };
    }

    private static InstallerOptions ApplyFlag(InstallerOptions options, string[] tokens, HashSet<string> seen, ref int index)
    {
        var token = tokens[index];
        var eq = token.IndexOf('=', StringComparison.Ordinal);
        var key = eq >= 0 ? token[..eq] : token;
        if (eq < 0 && Switches.TryGetValue(key, out var toggle))
        {
            EnsureUnique(seen, toggle.CanonicalName, key);
            return toggle.Apply(options);
        }
        if (ValueOptions.TryGetValue(key, out var option))
        {
            EnsureUnique(seen, option.CanonicalName, key);
            return option.Apply(options, NextValue(tokens, eq, key, ref index));
        }
        throw new InvalidDataException($"Unknown option '{key}'.");
    }

    private static void EnsureUnique(HashSet<string> seen, string canonicalName, string key)
    {
        if (!seen.Add(canonicalName))
            throw new InvalidDataException($"Duplicate option '{key}'.");
    }

    private static string NextValue(string[] tokens, int eq, string key, ref int index)
    {
        if (eq >= 0)
            return tokens[index][(eq + 1)..];
        if (index + 1 >= tokens.Length || tokens[index + 1].StartsWith('-', StringComparison.Ordinal))
            throw new InvalidDataException($"Option '{key}' requires a value.");
        return tokens[++index];
    }

    public static async Task<InstallerOptions> PromptMissingAsync(
        InstallerOptions options, TextReader input, TextWriter output, bool interactive)
    {
        if (!interactive || options.NoInteraction)
        {
            if (string.IsNullOrWhiteSpace(options.Target))
                throw new InvalidDataException("Missing project name. Usage: larasharp new <name> [options]");
            InstallerValidator.ValidateCompatibility(options);
            return options;
        }

        if (string.IsNullOrWhiteSpace(options.Target))
            options = options with { Target = await PromptTextAsync("What is the name of your project?", input, output).ConfigureAwait(false) };
        options = await PromptDriversAsync(options, input, output).ConfigureAwait(false);
        if (!options.GitSpecified)
            options = options with { InitializeGit = await PromptYesNoAsync("Would you like to initialize a Git repository?", false, input, output).ConfigureAwait(false) };
        InstallerValidator.ValidateCompatibility(options);
        return options;
    }

    private static async Task<InstallerOptions> PromptDriversAsync(InstallerOptions options, TextReader input, TextWriter output)
    {
        if (!options.DatabaseSpecified)
            options = options with { Database = await PromptChoiceAsync("database", "Which database will your application use?", InstallerOptions.Databases, options.Database, input, output).ConfigureAwait(false) };
        if (!options.CacheSpecified)
        {
            var cacheChoices = options.Database is "none" or "sqlite" ? InstallerOptions.NoDatabaseCaches : InstallerOptions.Caches;
            options = options with { Cache = await PromptChoiceAsync("cache", "Which cache store will your application use?", cacheChoices, options.Cache, input, output).ConfigureAwait(false) };
        }
        if (!options.QueueSpecified)
        {
            var queueChoices = options.Database is "none" or "sqlite" ? InstallerOptions.NoDatabaseQueues : InstallerOptions.Queues;
            options = options with { Queue = await PromptChoiceAsync("queue", "Which queue connection will your application use?", queueChoices, options.Queue, input, output).ConfigureAwait(false) };
        }
        if (!options.MailSpecified)
            options = options with { Mail = await PromptChoiceAsync("mail", "Which mailer will your application use?", InstallerOptions.Mailers, options.Mail, input, output).ConfigureAwait(false) };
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

    private static async Task<string> PromptChoiceAsync(string option, string question, string[] choices, string fallback, TextReader input, TextWriter output)
    {
        await output.WriteAsync($"{question} [{string.Join("/", choices)}] (default: {fallback}): ").ConfigureAwait(false);
        var answer = (await input.ReadLineAsync().ConfigureAwait(false))?.Trim();
        return string.IsNullOrEmpty(answer) ? fallback : InstallerOptions.ValidateChoice(option, answer, choices);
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
