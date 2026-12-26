namespace Larasharp.Framework.Tenancy.Central;

/// <summary>Writes the commands that the operator must run in a cell.</summary>
internal static class CellCommand
{
    /// <summary>Finishes a tenant. It repeats the hostnames, because only the cell knows for sure which ones the application reserves.</summary>
    internal static string FinishTenant(string code, IEnumerable<string> hostnames) =>
        string.Join(' ', hostnames.Select(static hostname => $"--hostname={hostname}").Prepend($"tenant:create {code}"));
}
