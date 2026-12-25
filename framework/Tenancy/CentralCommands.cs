namespace Larasharp.Framework.Tenancy;

/// <summary>The framework commands that work on the whole application and must not run inside a tenant.</summary>
internal static class CentralCommands
{
    private static readonly string[] Namespaces = ["migrate:", "db:", "tenant:", "queue:", "schedule:", "cell:"];
    private static readonly string[] Names = ["migrate", "down", "up", "serve"];

    internal static bool Contains(string command) =>
        Names.Contains(command) || Namespaces.Any(prefix => command.StartsWith(prefix, StringComparison.Ordinal));
}
