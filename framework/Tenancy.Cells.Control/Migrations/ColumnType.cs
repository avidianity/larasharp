namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>The type of a column, without its length. A domain counts as the type below it.</summary>
/// <param name="Schema">The schema of the type, or nothing for a type that a pending migration creates without a schema.</param>
/// <param name="Name">Its name, for example <c>int4</c>. For an array, this is the type of an element.</param>
/// <param name="Kind">What is known about the type.</param>
/// <param name="IsArray">Whether the column has an array of the type.</param>
/// <param name="Collation">The collation of the column, or null when it is the one of the type.</param>
internal sealed record ColumnType(string Schema, string Name, TypeKind Kind, bool IsArray = false, ExistingCollation? Collation = null)
{
    internal bool IsText => this is { Kind: TypeKind.BuiltIn, IsArray: false, Name: "text" or "varchar" or "bpchar" };

    internal bool IsJsonb => this is { Kind: TypeKind.BuiltIn, IsArray: false, Name: "jsonb" };

    /// <summary>Sets the collation of a column. For a text, <c>collate "default"</c> is the same as nothing.</summary>
    internal ColumnType With(ExistingCollation collation) =>
        this is { Kind: TypeKind.BuiltIn, Name: "text" or "varchar" or "bpchar" } && collation is { Schema: "pg_catalog", Name: "default" }
            ? this
            : this with { Collation = collation };

    internal static ColumnType BuiltIn(string name) => new("pg_catalog", name, TypeKind.BuiltIn);
}
