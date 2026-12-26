namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>A row of <c>pg_type</c>.</summary>
/// <param name="Id">Its number in the catalog.</param>
/// <param name="Type">What the check needs to know about it.</param>
/// <param name="Collation">The number of its collation, or 0.</param>
/// <param name="Base">The number of the type below a domain, or 0.</param>
/// <param name="Array">The number of the type for arrays of it, or 0.</param>
internal sealed record CatalogType(long Id, ExistingType Type, long Collation, long Base, long Array);
