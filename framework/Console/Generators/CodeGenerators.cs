using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Stubs;

namespace Larasharp.Framework.Console.Generators;

internal static class CodeGenerators
{
    private const string Module = "app/Modules/{{module}}/";
    private const string Http = Module + "Http/";

    private static readonly StubGenerator ModuleProvider = new("make:module {module}", ("Module", Module + "{{module}}Module.cs"));

    private static readonly IGenerator[] Generators =
    [
        new StubGenerator("make:provider {name}", ["ServiceProvider"], ("Provider", "app/Providers/{{name}}ServiceProvider.cs")),
        new StubGenerator("make:command {name}", ["Command"], ("Command", "app/Console/Commands/{{name}}Command.cs")),
        new StubGenerator("make:middleware {name}", ["Middleware"], ("Middleware", "app/Http/Middleware/{{name}}Middleware.cs")),
        new StubGenerator("make:seeder {name}", ["Seeder"], ("Seeder", "database/seeders/{{name}}Seeder.cs")),
        new TestGenerator(),
        ModuleProvider,
        new StubGenerator("make:job {module} {name}", ["Job"], ("Job", Module + "Jobs/{{name}}Job.cs")),
        new StubGenerator("make:mail {module} {name}", ["Mail"], ("Mail", Module + "Mail/{{name}}Mail.cs")),
        new StubGenerator("make:notification {module} {name}", ["Notification"], ("Notification", Module + "Notifications/{{name}}Notification.cs")),
        new StubGenerator("make:policy {module} {name}", ["Policy"], ("Policy", Module + "Policies/{{name}}Policy.cs")),
        new StubGenerator("make:mcp-tool {module} {name}", ["Tool"],
            ("McpTool", Module + "Mcp/{{name}}Tool.cs"),
            ("McpInput", Module + "Mcp/{{name}}Input.cs"),
            ("McpJson", Module + "Mcp/{{name}}Json.cs"),
            ("McpValidator", Module + "Mcp/{{name}}InputValidator.cs")),
        new StubGenerator("make:mcp-resource {module} {name}", ["Resource"], ("McpResource", Module + "Mcp/{{name}}Resource.cs")),
        new StubGenerator("make:mcp-prompt {module} {name}", ["Prompt"], ("McpPrompt", Module + "Mcp/{{name}}Prompt.cs")),
        new StubGenerator("make:event {module} {name}", ("Event", Module + "Events/{{name}}.cs")),
        new StubGenerator("make:listener {module} {name} {event}", ("Listener", Module + "Listeners/{{name}}.cs")),
        new StubGenerator("make:channel {module} {name}", ["Channel"], ("Channel", Module + "Channels/{{name}}Channel.cs")),
        new StubGenerator("make:validator {module} {name}", ["Validator"], ("Validator", Http + "Validators/{{name}}Validator.cs")),
        new StubGenerator("make:controller {module} {name}", ["Controller"],
            ("Controller", Http + "Controllers/{{name}}Controller.cs"),
            ("Request", Http + "Requests/{{name}}Request.cs"),
            ("Validator", Http + "Validators/{{name}}Validator.cs"),
            ("Action", Module + "Actions/{{name}}Action.cs"),
            ("Tests", "tests/Feature/Modules/{{module}}/{{name}}Tests.cs")),
    ];

    internal static void Register(CommandRegistry line, string root)
    {
        foreach (var generator in Generators)
        {
            var (name, parts) = SignatureTokenizer.Tokenize(generator.Signature);
            var parameterNames = parts
                .Where(part => !part.StartsWith("{--", StringComparison.Ordinal))
                .Select(part => Parameter.Read(part).Name)
                .ToArray();
            line.Register(generator.Signature, CommandRegistry.Message(name), (args, output) =>
            {
                foreach (var parameterName in parameterNames)
                {
                    if (args.Get(parameterName) is { } value)
                        Validate(value);
                }
                var (appNamespace, testNamespace) = ProjectRoot.Namespaces(root);
                var files = generator switch
                {
                    StubGenerator stub => stub.Render(args, appNamespace, testNamespace).ToList(),
                    TestGenerator => TestGenerator.Render(args, appNamespace, testNamespace).ToList(),
                    _ => generator.Render(args).ToList(),
                };
                if (generator != ModuleProvider && args.Get("module") is not null)
                {
                    var provider = ModuleProvider.Render(args, appNamespace, testNamespace).Single();
                    if (!File.Exists(Path.Combine(root, provider.RelativePath)))
                        files.Insert(0, provider);
                }
                return Generate(root, files, output);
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

    private static async Task Generate(string root, List<SourceFile> files, TextWriter output)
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
