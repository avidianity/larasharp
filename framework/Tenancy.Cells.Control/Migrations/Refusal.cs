namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Why one statement is refused.</summary>
/// <param name="Reason">What the statement does, as the rest of a sentence that starts with the statement.</param>
/// <param name="WayOut">What to write instead.</param>
internal sealed record Refusal(string Reason, string WayOut)
{
    /// <summary>The end of a reason for a table that is neither new nor in the database.</summary>
    internal const string UnknownTable =
        "it is not sure which table this is. The database does not have it, or a pending migration creates a table with the same name in another schema.";

    internal const string NameTable =
        "Write the name with its schema, the same way each time. If a pending migration creates the table, create it first.";

    /// <summary>The last step of a change that takes something away from the old version.</summary>
    internal const string NextLine =
        "For a tenant database, do it in the first version of a new version line, and move the tenants to a cell of that line. In the central database, keep the old form.";
}
