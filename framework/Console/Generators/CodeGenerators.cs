using Larasharp.Platform.Console.Stubs;

namespace Larasharp.Platform.Console.Generators;

internal static class CodeGenerators
{
    internal static void Register(CommandLine line, string root)
    {
        Register("make:module", "{module}", Templates.Module);
        Register("make:endpoint", "{module} {name}", Templates.Endpoint);
        Register("make:event", "{module} {name}", Templates.Event);
        Register("make:listener", "{module} {name} {event}", Templates.Listener);

        void Register(string name, string parameters, Func<Arguments, IEnumerable<SourceFile>> render)
        {
            line.Register($"{name} {parameters}", CommandLine.Message(name), (args, output) =>
            {
                foreach (var key in parameters.Split(' '))
                    Validate(args.Get(key[1..^1])!);
                return Generate(root, render(args).ToArray(), output);
            });
        }
    }

    private static void Validate(string name)
    {
        if (name.Length is < 1 or > 100 || !char.IsAsciiLetterUpper(name[0]) || !name.All(char.IsAsciiLetterOrDigit)
            || Reserved.Contains(name))
            throw new InvalidDataException(CommandLine.Message("name"));
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "AUX", "NUL", "PRN", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static async Task Generate(string root, SourceFile[] files, TextWriter output)
    {
        foreach (var file in files)
            file.Check(root);
        var created = new List<string>();
        try
        {
            foreach (var file in files)
            {
                var path = Path.Combine(root, file.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var stream = File.Open(path, FileMode.CreateNew);
                created.Add(path);
                using var writer = new StreamWriter(stream);
                await writer.WriteLineAsync(file.Content).ConfigureAwait(false);
            }
        }
        catch
        {
            foreach (var path in created)
                File.Delete(path);
            throw;
        }
        foreach (var file in files)
            await output.WriteLineAsync(file.RelativePath).ConfigureAwait(false);
    }
}
