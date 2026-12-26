namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>What the check knows about a type.</summary>
internal enum TypeKind
{
    /// <summary>A domain, composite type, range or another type about which nothing is sure.</summary>
    Other,

    /// <summary>A type of PostgreSQL itself.</summary>
    BuiltIn,

    /// <summary>An enum, whose values can always be compared.</summary>
    Enum,

    /// <summary>A type that belongs to an extension, and is not a domain.</summary>
    Extension,
}
