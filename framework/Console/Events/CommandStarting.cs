namespace Larasharp.Framework.Console.Events;

/// <summary>Dispatched before a console command handler begins executing.</summary>
public sealed record CommandStarting(string Command, IReadOnlyList<string> Arguments);
