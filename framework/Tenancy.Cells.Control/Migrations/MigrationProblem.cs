namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Why a migration must not run while the old version of the application still works.</summary>
/// <param name="Migration">The name of its file.</param>
/// <param name="Reason">What is wrong, in one or more sentences.</param>
/// <param name="WayOut">What the developer or operator can do instead.</param>
internal sealed record MigrationProblem(string Migration, string Reason, string WayOut);
