using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Bootstrap.Console;

/// <summary>Runs commands with the console kernel of the application.</summary>
internal sealed class ApplicationCommandLine(ApplicationDefinition definition, IHostEnvironment environment) : ICommandLine
{
    public Task<int> RunAsync(IReadOnlyList<string> arguments, TextWriter output, TextWriter errorOutput, CancellationToken cancellationToken = default)
    {
        var root = environment.ContentRootPath;
        return new ConsoleKernel(definition, root, ProjectRoot.IsSource(root))
            .RunAsync([.. arguments], output, errorOutput, input: null, cancellationToken);
    }
}
