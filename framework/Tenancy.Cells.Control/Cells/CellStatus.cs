namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The values of <c>framework.cells.status</c>.</summary>
internal static class CellStatus
{
    /// <summary>It never served a tenant, and <c>cell:create</c> is not finished.</summary>
    internal const string Creating = "creating";

    internal const string Active = "active";

    /// <summary>It serves its tenants, and gets no other ones.</summary>
    internal const string Draining = "draining";

    /// <summary>It is empty, and its login is blocked. The row stays, so nobody can use its name again.</summary>
    internal const string Retired = "retired";
}
