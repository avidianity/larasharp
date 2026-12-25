using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>This process, as the other parts of the deployment see it.</summary>
/// <param name="Cell">The name of the cell, or an empty text outside of a cell and in a router.</param>
/// <param name="Role">What the process does: <c>serve</c>, <c>queue</c>, <c>schedule</c>, <c>router</c>, or <c>command</c>.</param>
internal sealed record CellProcess(string Cell, string Role)
{
    internal const string Serve = "serve";
    internal const string Command = "command";
    internal const string Router = "router";
    private static readonly HashSet<string> Unattached = new(["cell:install", "cell:describe", "cell:migrate"], StringComparer.Ordinal);

    internal Guid Id { get; } = Guid.CreateVersion7();

    /// <summary>Gets the name of the machine or container, only for people who read the table.</summary>
    internal string Host { get; } = Environment.MachineName;

    internal string Version { get; } = new HttpOptions().BuildVersion;

    internal bool HasCell => Cell.Length > 0;

    /// <summary>Gets a value indicating whether the process must not start without the tenants of its cell.</summary>
    internal bool IsLongRunning => Role != Command;

    /// <summary>Gets a value indicating whether the process works before the cell or its tables exist, and never for a tenant.</summary>
    internal bool IsUnattached { get; private init; }

    internal static CellProcess Of(string cell, RunningCommand? command, bool isServer) => new(cell, RoleOf(command, isServer))
    {
        IsUnattached = command is not null && Unattached.Contains(command.Name),
    };

    private static string RoleOf(RunningCommand? command, bool isServer) => command?.Name switch
    {
        "queue:work" => "queue",
        "schedule:work" => "schedule",
        null when isServer => Serve,
        _ => Command,
    };
}
