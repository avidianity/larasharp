using Larasharp.Framework.Console.Generators;

namespace Larasharp.Framework.Console;

public sealed class CommandRegistry
{
    private readonly SortedDictionary<string, Command> commands = new(StringComparer.Ordinal);

    public static CommandRegistry Create(string root, bool source = true)
    {
        var line = new CommandRegistry();
        line.Register("list", Message("list"), line.List);
        line.Register("help {command?}", Message("help"), line.Help);
        if (source)
            CodeGenerators.Register(line, root);
        return line;
    }

    public void Register(string signature, string description, Func<Arguments, TextWriter, Task> handle)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(signature);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(handle);
        var command = new Command(signature, description, handle);
        if (!commands.TryAdd(command.Name, command))
            throw new ArgumentException($"Duplicate command: {command.Name}", nameof(signature));
    }

    public async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            await Dispatch(args, output).ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 1;
        }
    }

    public static string Message(string key) => Message(key, AppContext.BaseDirectory);

    internal static string Message(string key, string baseDirectory)
    {
        var prefix = key + " ";
        var path = Path.Combine(baseDirectory, "lang", "en", "cli.txt");
        if (File.Exists(path) && FindMessage(File.ReadLines(path), prefix) is { } disk)
            return disk;
        using var stream = typeof(CommandRegistry).Assembly.GetManifestResourceStream("Larasharp.Framework.Console.cli.txt")!;
        using var reader = new StreamReader(stream);
        return FindMessage(ReadAllLines(reader), prefix)
            ?? throw new KeyNotFoundException($"Missing CLI message key '{key}'.");
    }

    private static string? FindMessage(IEnumerable<string> lines, string prefix)
    {
        var match = lines.FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        return match is null ? null : match[prefix.Length..];
    }

    private static IEnumerable<string> ReadAllLines(TextReader reader)
    {
        while (reader.ReadLine() is { } line)
            yield return line;
    }

    private Task Dispatch(string[] args, TextWriter output)
    {
        if (args.Length == 0)
            return List(new Arguments(), output);
        if (IsHelp(args[0]))
        {
            var rest = args.Skip(1).ToArray();
            return rest.TakeWhile(token => token != "--").Any(IsHelp)
                ? Show("help", output)
                : Help(Find("help").Parse(rest), output);
        }

        var command = Find(args[0]);
        var tokens = args.Skip(1);
        if (HasHelp(command, tokens))
            return Show(command.Name, output);
        return command.Handle(command.Parse(tokens), output);
    }

    private static bool HasHelp(Command command, IEnumerable<string> tokens)
    {
        var expectValue = false;
        foreach (var token in tokens)
        {
            if (expectValue)
            {
                expectValue = false;
                continue;
            }
            if (token == "--")
                return false;
            if (IsHelp(token))
                return true;
            expectValue = command.TakesValue(token);
        }
        return false;
    }

    private static bool IsHelp(string token) => token is "-h" or "--help";

    private Command Find(string name) =>
        commands.TryGetValue(name, out var command) ? command : throw new InvalidDataException(Message("unknown"));

    private Task Help(Arguments args, TextWriter output) => Show(args.Get("command"), output);

    private Task Show(string? name, TextWriter output)
    {
        if (name is null)
            return List(new Arguments(), output);
        var command = Find(name);
        return output.WriteLineAsync($"{command.Signature}    {command.Description}");
    }

    private async Task List(Arguments args, TextWriter output)
    {
        foreach (var command in commands.Values)
            await output.WriteLineAsync($"{command.Name}    {command.Description}").ConfigureAwait(false);
    }
}
