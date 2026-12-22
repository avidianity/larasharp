using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Stubs;
using System.Text.Json;

namespace Larasharp.Framework.Console.Generators;

internal sealed class StubGenerator(
    string signature,
    string[] nameSuffixes,
    params (string Stub, string Path)[] files) : IGenerator
{
    public StubGenerator(string signature, params (string Stub, string Path)[] files)
        : this(signature, [], files)
    {
    }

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

    private string Expand(string template, Arguments arguments, string appNamespace, string testNamespace)
    {
        var rawModule = arguments.Get("module") ?? string.Empty;
        var module = StripSuffix(rawModule, ["Module"]);
        var rawName = arguments.Get("name") ?? string.Empty;
        var name = StripSuffix(rawName, nameSuffixes);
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

    internal static string StripSuffix(string value, string[] suffixes)
    {
        foreach (var suffix in suffixes)
        {
            if (value.Length > suffix.Length && value.EndsWith(suffix, StringComparison.Ordinal))
                return value[..^suffix.Length];
        }
        return value;
    }
}
