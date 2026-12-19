using Larasharp.Framework.Console.Generators;

namespace Larasharp.Framework.Console;

internal sealed class CommandLine
{
    private readonly SortedDictionary<string, Command> commands = new(StringComparer.Ordinal);

    internal static CommandLine Create(string root)
    {
        var line = new CommandLine();
        line.Register("list", Message("list"), line.List);
        line.Register("help {command?}", Message("help"), line.Help);
        CodeGenerators.Register(line, root);
        return line;
    }

    internal void Register(string signature, string description, Func<Arguments, TextWriter, Task> handle)
    {
        var command = new Command(signature, description, handle);
        commands.Add(command.Name, command);
    }

    internal async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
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

    internal static string Message(string key)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "lang", "en", "cli.txt");
        var prefix = key + " ";
        return File.ReadLines(path).First(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
    }

    private Task Dispatch(string[] args, TextWriter output)
    {
        if (args.Length == 0)
            return List(new Arguments(), output);
        if (IsHelp(args[0]))
            return Help(Find("help").Parse(args.Skip(1)), output);

        var command = Find(args[0]);
        var tokens = args.Skip(1);
        if (tokens.TakeWhile(token => token != "--").Any(IsHelp))
            return Show(command.Name, output);
        return command.Handle(command.Parse(tokens), output);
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
