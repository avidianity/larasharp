using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Logging;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Logging;

[CommandSignature("pail {--level=} {--filter=} {--user=}", "Follow the daily application log.")]
internal sealed class PailCommand(string root) : ScopedCommand<LogFiles>(root)
{
    protected override Task ExecuteAsync(LogFiles service, Arguments arguments, TextWriter output, CancellationToken token) =>
        service.PailAsync(output, ParseFilter(arguments), token);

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
