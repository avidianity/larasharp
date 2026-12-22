using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Tests.Support.Bootstrap;

[CommandSignature("journey:echo {text}", "Echoes input text for end-to-end tests.")]
internal sealed class JourneyEchoCommand : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var text = arguments.Get("text") ?? string.Empty;
        return output.WriteLineAsync($"echo:{text}".AsMemory(), cancellationToken);
    }
}
