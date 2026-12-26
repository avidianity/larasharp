using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Logging.Commands;

[CommandSignature("pail {--level=} {--filter=} {--user=}", "Follow the daily application log.")]
internal sealed class PailCommand(LogFiles files) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        files.PailAsync(output, ParseFilter(arguments), cancellationToken);

    internal static PailFilter? ParseFilter(Arguments arguments)
    {
        var rawLevel = arguments.Get("level");
        Severity? level = null;
        if (!string.IsNullOrWhiteSpace(rawLevel))
        {
            if (!Enum.TryParse<Severity>(rawLevel, ignoreCase: true, out var parsed))
                throw new ArgumentException($"Unknown log level '{rawLevel}'.", nameof(arguments));
            level = parsed;
        }

        var filter = arguments.Get("filter");
        var actor = arguments.Get("user");
        var candidate = new PailFilter(level, string.IsNullOrEmpty(filter) ? null : filter, string.IsNullOrEmpty(actor) ? null : actor);
        return candidate.IsEmpty ? null : candidate;
    }
}
