namespace Larasharp.Framework.Console;

/// <summary>Optional metadata applied when registering a console command.</summary>
public sealed record CommandOptions(
    IReadOnlyList<string>? Aliases = null,
    bool Hidden = false,
    bool Isolatable = false);
