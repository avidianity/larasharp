namespace Larasharp.Framework.Console;

/// <summary>Optional metadata applied when registering a console command.</summary>
public sealed record CommandOptions(
    IReadOnlyList<string>? Aliases = null,
    bool Hidden = false,
    bool Isolatable = false)
{
    /// <summary>True when the command handler records <see cref="ConsoleTelemetry"/> inside its booted host.</summary>
    internal bool RecordsOwnTelemetry { get; init; }
}
