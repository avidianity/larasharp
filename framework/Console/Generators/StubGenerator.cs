using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Stubs;
using System.Text.Json;

namespace Larasharp.Framework.Console.Generators;

internal sealed class StubGenerator(string signature, params (string Stub, string Path)[] files) : IGenerator
{
    public string Signature { get; } = signature;

    public IEnumerable<SourceFile> Render(Arguments arguments) => Render(arguments, "Larasharp.App", "Larasharp.Tests");

    internal IEnumerable<SourceFile> Render(Arguments arguments, string appNamespace, string testNamespace)
    {
        foreach (var (stub, path) in files)
        {
            using var stream = typeof(SourceFile).Assembly.GetManifestResourceStream(typeof(SourceFile), stub + ".stub")
                ?? throw new InvalidDataException(stub);
            using var reader = new StreamReader(stream);
            yield return new SourceFile(Expand(path, arguments, appNamespace, testNamespace).Replace('/', Path.DirectorySeparatorChar),
                Expand(reader.ReadToEnd(), arguments, appNamespace, testNamespace));
        }
    }

    private static string Expand(string template, Arguments arguments, string appNamespace, string testNamespace)
    {
        var module = arguments.Get("module") ?? string.Empty;
        var name = arguments.Get("name") ?? string.Empty;
        var eventName = arguments.Get("event");
        var eventType = eventName is null ? null
            : string.Equals(name, "Events", StringComparison.Ordinal) ? $"{appNamespace}.Modules.{module}.Events.{eventName}"
            : string.Equals(name, eventName, StringComparison.Ordinal) ? $"Events.{eventName}"
            : eventName;
        var slug = JsonNamingPolicy.KebabCaseLower;
        return template
            .Replace("Larasharp.App", appNamespace, StringComparison.Ordinal)
            .Replace("Larasharp.Tests", testNamespace, StringComparison.Ordinal)
            .Replace("{{module}}", module, StringComparison.Ordinal)
            .Replace("{{name}}", name, StringComparison.Ordinal)
            .Replace("{{event}}", eventType, StringComparison.Ordinal)
            .Replace("{{moduleSlug}}", slug.ConvertName(module), StringComparison.Ordinal)
            .Replace("{{nameSlug}}", slug.ConvertName(name), StringComparison.Ordinal);
    }
}
