using Larasharp.Framework.Console;
using Larasharp.Framework.Http;
using System.Reflection;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

[CommandSignature("lang:publish {--force}", "Publish default language files into lang/en/.", Boots = false, SourceOnly = true)]
internal sealed class LangPublishCommand(string root) : RuntimeCommand
{
    private static readonly (string FileName, Func<string> Read)[] Files =
    [
        ("http.json", static () => ReadResource(typeof(MessageCatalog).Assembly, "Larasharp.Framework.Http.Lang.http.json")),
        ("http-validation.json", static () => ReadResource(typeof(MessageCatalog).Assembly, "Larasharp.Framework.Http.Lang.http-validation.json")),
        ("cli.txt", static () => ReadResource(typeof(CommandRegistry).Assembly, "Larasharp.Framework.Console.cli.txt")),
        (RuntimeCommands.TextsFile, static () => string.Concat(RuntimeCommands.Texts.Select(static text => $"{text.Key} {text.Value}\n"))),
    ];

    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var force = arguments.Has("force");
        var targetDir = Path.Combine(root, "lang", "en");
        Directory.CreateDirectory(targetDir);

        foreach (var (fileName, read) in Files)
        {
            var target = Path.Combine(targetDir, fileName);
            if (File.Exists(target) && !force)
            {
                await output.WriteLineAsync($"Skipped existing lang/en/{fileName} (use --force to overwrite).".AsMemory(), cancellationToken).ConfigureAwait(false);
                continue;
            }
            await File.WriteAllTextAsync(target, read(), cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"Published lang/en/{fileName}".AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    private static string ReadResource(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded language resource '{name}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
