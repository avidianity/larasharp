using Larasharp.Framework.Console;
using Larasharp.Framework.Http;
using System.Reflection;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Configuration;

internal sealed class LangPublishCommand(string root) : RuntimeCommand("lang:publish {--force}")
{
    private static readonly (string FileName, Assembly Assembly, string ResourceName)[] Files =
    [
        ("http.json", typeof(MessageCatalog).Assembly, "Larasharp.Framework.Http.Lang.http.json"),
        ("http-validation.json", typeof(MessageCatalog).Assembly, "Larasharp.Framework.Http.Lang.http-validation.json"),
        ("cli.txt", typeof(CommandRegistry).Assembly, "Larasharp.Framework.Console.cli.txt"),
        ("runtime.txt", typeof(RuntimeCommands).Assembly, "Larasharp.Framework.Bootstrap.runtime.txt"),
    ];

    public override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var force = arguments.Has("force");
        var targetDir = Path.Combine(root, "lang", "en");
        Directory.CreateDirectory(targetDir);

        foreach (var (fileName, assembly, resourceName) in Files)
        {
            var target = Path.Combine(targetDir, fileName);
            if (File.Exists(target) && !force)
            {
                await output.WriteLineAsync($"Skipped existing lang/en/{fileName} (use --force to overwrite).".AsMemory(), cancellationToken).ConfigureAwait(false);
                continue;
            }
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Missing embedded language resource '{resourceName}'.");
            using var reader = new StreamReader(stream);
            var content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(target, content, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"Published lang/en/{fileName}".AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }
}
