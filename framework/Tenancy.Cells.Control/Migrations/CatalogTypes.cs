namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Resolves the types of columns in the catalog.</summary>
internal sealed class CatalogTypes(IReadOnlyList<CatalogType> types, IReadOnlyDictionary<long, ExistingCollation> collations)
{
    private readonly Dictionary<long, CatalogType> byId = types.ToDictionary(static type => type.Id);
    private readonly Dictionary<long, CatalogType> byArray = types.Where(static type => type.Array != 0).ToDictionary(static type => type.Array);

    internal IReadOnlyList<ExistingType> All => [.. types.Select(static type => type.Type)];

    /// <summary>Finds the type below all domains, also below the domain of an element.</summary>
    internal ColumnType Of(long id, long collation)
    {
        var type = WithoutDomain(byId[id]);
        var element = byArray.TryGetValue(type.Id, out var found) ? WithoutDomain(found) : null;
        var (schema, name, _, kind) = (element ?? type).Type;
        return new ColumnType(schema, name, kind, element is not null, collation == type.Collation ? null : collations[collation]);
    }

    private CatalogType WithoutDomain(CatalogType type)
    {
        while (type.Base != 0)
            type = byId[type.Base];
        return type;
    }
}
