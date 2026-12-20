using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Stubs;

namespace Larasharp.Framework.Console.Generators;

internal static class CodeGenerators
{
    private const string Module = "app/Modules/{{module}}/";
    private const string Version = Module + "Http/V1/";

    private static readonly IGenerator[] Generators =
    [
        new StubGenerator("make:provider {name}", ("Provider", "app/Providers/{{name}}ServiceProvider.cs")),
        new StubGenerator("make:command {name}", ("Command", "app/Console/Commands/{{name}}Command.cs")),
        new StubGenerator("make:module {module}", ("Module", Module + "{{module}}Module.cs")),
        new StubGenerator("make:job {module} {name}", ("Job", Module + "Jobs/{{name}}Job.cs")),
        new StubGenerator("make:event {module} {name}", ("Event", Module + "Events/{{name}}.cs")),
        new StubGenerator("make:listener {module} {name} {event}", ("Listener", Module + "Listeners/{{name}}.cs")),
        new StubGenerator("make:controller {module} {name}",
            ("Controller", Version + "Controllers/{{name}}Controller.cs"),
            ("Request", Version + "Requests/{{name}}Request.cs"),
            ("Validator", Version + "Validators/{{name}}Validator.cs"),
            ("Action", Module + "Actions/{{name}}Action.cs"),
            ("Tests", "tests/Feature/Modules/{{module}}/{{name}}Tests.cs")),
    ];

    internal static void Register(CommandRegistry line, string root)
    {
        foreach (var generator in Generators)
        {
            var parts = generator.Signature.Split(' ');
            line.Register(generator.Signature, CommandRegistry.Message(parts[0]), (args, output) =>
            {
                foreach (var parameter in parts.Skip(1))
                    Validate(args.Get(parameter[1..^1])!);
                return Generate(root, generator.Render(args).ToArray(), output);
            });
        }
    }

    private static void Validate(string name)
    {
        if (name.Length is < 1 or > 100 || !char.IsAsciiLetterUpper(name[0]) || !name.All(char.IsAsciiLetterOrDigit)
            || Reserved.Contains(name))
            throw new InvalidDataException(CommandRegistry.Message("name"));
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
                await writer.WriteAsync(file.Content).ConfigureAwait(false);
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
