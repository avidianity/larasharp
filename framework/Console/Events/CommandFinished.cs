namespace Larasharp.Framework.Console.Events;

/// <summary>Dispatched after a console command handler completes execution.</summary>
public sealed record CommandFinished(string Command, IReadOnlyList<string> Arguments, int ExitCode);
