using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Stubs;
using System.Text.Json;

namespace Larasharp.Framework.Console.Generators;

internal sealed class StubGenerator(string signature, params (string Stub, string Path)[] files) : IGenerator
{
    public string Signature { get; } = signature;

    public IEnumerable<SourceFile> Render(Arguments arguments)
    {
        foreach (var (stub, path) in files)
        {
            using var stream = typeof(SourceFile).Assembly.GetManifestResourceStream(typeof(SourceFile), stub + ".stub")
                ?? throw new InvalidDataException(stub);
            using var reader = new StreamReader(stream);
            yield return new SourceFile(Expand(path, arguments).Replace('/', Path.DirectorySeparatorChar),
                Expand(reader.ReadToEnd(), arguments));
        }
    }

    private static string Expand(string template, Arguments arguments)
    {
        var module = arguments.Get("module") ?? string.Empty;
        var name = arguments.Get("name") ?? string.Empty;
        var eventName = arguments.Get("event");
        var eventType = eventName is null ? null
            : string.Equals(name, "Events", StringComparison.Ordinal) ? $"Larasharp.App.Modules.{module}.Events.{eventName}"
            : string.Equals(name, eventName, StringComparison.Ordinal) ? $"Events.{eventName}"
            : eventName;
        var slug = JsonNamingPolicy.KebabCaseLower;
        return template.Replace("{{module}}", module, StringComparison.Ordinal)
            .Replace("{{name}}", name, StringComparison.Ordinal)
            .Replace("{{event}}", eventType, StringComparison.Ordinal)
            .Replace("{{moduleSlug}}", slug.ConvertName(module), StringComparison.Ordinal)
            .Replace("{{nameSlug}}", slug.ConvertName(name), StringComparison.Ordinal);
    }
}
