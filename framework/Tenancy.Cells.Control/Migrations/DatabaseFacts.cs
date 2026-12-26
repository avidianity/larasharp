namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// What the catalog of the checked database says about the objects that already exist.
/// The caller reads it with <see cref="CatalogReader"/> while it holds the block for deployments, directly before the check, because a later change makes it wrong.
/// The connection needs the login and the database of the migration runner, because both decide what a name without a schema means.
/// </summary>
/// <param name="Tables">All tables except those of PostgreSQL itself.</param>
/// <param name="Types">All types.</param>
/// <param name="Collations">All collations.</param>
/// <param name="ExtensionClasses">The operator classes that belong to an extension.</param>
/// <param name="OwnFunctions">The functions that do not come with PostgreSQL, each as <c>name</c> and as <c>schema.name</c>.</param>
/// <param name="OwnOperators">The operators that come neither with PostgreSQL nor with an extension, each as <c>name</c> and as <c>schema.name</c>.</param>
/// <param name="OwnClasses">The operator classes that do not belong to an extension, and that PostgreSQL uses without being asked.</param>
/// <param name="OwnCasts">The casts that come neither with PostgreSQL nor with an extension.</param>
internal sealed record DatabaseFacts(
    IReadOnlyList<ExistingTable> Tables,
    IReadOnlyList<ExistingType> Types,
    IReadOnlyList<ExistingCollation> Collations,
    IReadOnlyList<ExistingName> ExtensionClasses,
    IReadOnlySet<string> OwnFunctions,
    IReadOnlySet<string> OwnOperators,
    IReadOnlyList<string> OwnClasses,
    IReadOnlyList<string> OwnCasts);
