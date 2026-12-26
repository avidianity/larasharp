using Google.Protobuf.Collections;
using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// Tells what a name means after the pending statements so far: something that they created, or something that already exists.
/// A name with a schema and the same name without one count as different, because the search path decides whether they are the same.
/// So a name without a schema is unknown when the pending statements create this name in more than one schema.
/// A name that fits neither is unknown, and the check refuses it.
/// </summary>
/// <param name="facts">What exists in the checked database.</param>
internal sealed class CreatedNames(DatabaseFacts facts)
{
    private static readonly string[] Comparisons = ["<", "<=", ">", ">="];

    private static readonly FrozenSet<string> BuiltInClasses = BuiltInNames.List(
        "text_ops varchar_ops text_pattern_ops varchar_pattern_ops bpchar_pattern_ops jsonb_ops jsonb_path_ops array_ops inet_ops");

    private static readonly FrozenSet<string> ExtensionClasses = BuiltInNames.List("gin_trgm_ops gist_trgm_ops vector_l2_ops vector_ip_ops vector_cosine_ops");

    private readonly Dictionary<string, NewTable> tables = new(StringComparer.Ordinal);
    private readonly HashSet<string> known = new(StringComparer.Ordinal);
    private readonly HashSet<string> types = new(StringComparer.Ordinal);
    private readonly HashSet<string> enums = new(StringComparer.Ordinal);

    /// <summary>The forms in which each name without its schema was created. A new object can hide another one when its schema comes first in the search path.</summary>
    private readonly Dictionary<string, HashSet<string>> forms = new(StringComparer.Ordinal);
    private readonly Dictionary<(ExistingTable Table, string Column), ColumnType> addedColumns = [];
    private readonly List<ForeignKey> keys = [];

    /// <summary>The foreign keys of all new tables.</summary>
    internal IReadOnlyList<ForeignKey> Keys => keys;

    /// <summary>The statement that is checked now.</summary>
    internal Place Place { get; set; }

    /// <summary>Adds a table, or returns false when a pending migration already created it.</summary>
    internal bool AddTable(RangeVar name, NewTable table)
    {
        NoteName(name);
        return tables.TryAdd(Show(name), table);
    }

    /// <summary>Notes the name of any new object, which can hide another one.</summary>
    internal void NoteName(RangeVar name) => NoteName(name.Relname, Show(name));

    internal void NoteName(RepeatedField<Node> name) => NoteName(name[^1].String.Sval, Show(name));

    private void NoteName(string name, string form)
    {
        if (!forms.TryGetValue(name, out var known))
            forms[name] = known = new(StringComparer.Ordinal);
        known.Add(form);
    }

    /// <summary>Whether more than one new object could have this name, written as in SQL.</summary>
    private bool IsUnsure(string name) => forms.Any(form => form.Value.Count > 1 && PgIdentifier.Quote(form.Key) == name);

    private NewTable? Find(string name) => IsUnsure(name) ? null : tables.GetValueOrDefault(name);

    internal bool HasTable(RangeVar name) => HasTable(Show(name));

    /// <summary>Whether a pending migration created the table, and the running version does not know it.</summary>
    internal bool HasTable(string name) => Find(name) is not null && !known.Contains(name);

    internal NewTable? FindTable(RangeVar name) => HasTable(name) ? tables[Show(name)] : null;

    /// <summary>Makes the tables so far count as existing ones, because the running version knows them.</summary>
    internal void ForgetTables() => known.UnionWith(tables.Keys);

    /// <summary>Whether it is sure which table the name means.</summary>
    internal bool IsSure(RangeVar name) => Find(Show(name)) is not null || FindExisting(name) is not null;

    /// <summary>Notes a column that a statement adds to a table that the running version knows.</summary>
    internal void AddColumn(RangeVar table, ColumnDef column)
    {
        if (TypeOf(column) is not { } type)
            return;
        if (Find(Show(table)) is { } created)
            created.AddColumn(Show(table), column.Colname, type);
        else if (FindExisting(table) is { } existing)
            addedColumns[(existing, column.Colname)] = type;
    }

    /// <summary>Finds the type of a column of any table, or null when it is not sure.</summary>
    internal ColumnType? FindColumn(RangeVar table, string column)
    {
        if (Find(Show(table)) is { } created)
            return created.FindColumn(Show(table), column);
        return FindExisting(table) is { } existing
            ? addedColumns.GetValueOrDefault((existing, column)) ?? existing.Columns.GetValueOrDefault(column)
            : null;
    }

    internal void AddKey(NewTable child, string name, IReadOnlyList<string> columns, Constraint rule) => keys.Add(new ForeignKey(
        child,
        name,
        columns,
        Find(Show(rule.Pktable)),
        HasTable(rule.Pktable),
        FindExisting(rule.Pktable),
        rule,
        Place));

    /// <summary>Adds a type that hides no domain and no code.</summary>
    internal void AddType(string name, bool isEnum)
    {
        types.Add(name);
        if (isEnum)
            enums.Add(name);
    }

    private bool HasType(string name) => types.Contains(name) && !IsUnsure(name);

    /// <summary>Whether the type surely hides no domain and no code: a pending migration creates it in this way, or it is an enum of the database.</summary>
    internal bool IsPlain(TypeName type) => HasType(Show(type.Names)) || IsEnum(type);

    internal bool IsEnum(TypeName type) => FindType(type) is { Kind: TypeKind.Enum };

    /// <summary>Whether the type belongs to an extension. Without a default, a column of it changes no row.</summary>
    internal bool IsFromExtension(TypeName type) => FindExisting(type.Names) is { Kind: TypeKind.Extension };

    /// <summary>Finds the type of a column as PostgreSQL would store it, or null when it is not sure.</summary>
    internal ColumnType? TypeOf(ColumnDef column)
    {
        if (column.TypeName is not { PctType: false, Setof: false } written || FindType(written) is not { } type)
            return null;
        type = type with { IsArray = written.ArrayBounds.Count > 0 };
        if (column.CollClause is null)
            return type;
        return FindCollation(column.CollClause.Collname) is { } collation ? type.With(collation) : null;
    }

    private ColumnType? FindType(TypeName type)
    {
        if (ColumnTypes.FindBuiltIn(type) is { } builtIn)
            return ColumnType.BuiltIn(builtIn);
        if (FindExisting(type.Names) is { } existing)
            return existing.Kind == TypeKind.Other ? null : new ColumnType(existing.Schema, existing.Name, existing.Kind);
        var name = Show(type.Names);
        return HasType(name) && enums.Contains(name) ? new ColumnType("", name, TypeKind.Enum) : null;
    }

    internal ExistingCollation? FindCollation(RepeatedField<Node> name) => facts.Collations.FirstOrDefault(found => found.IsMeantBy(name));

    /// <summary>Whether a function that does not come with PostgreSQL has this name.</summary>
    internal bool HasOwnFunction(IEnumerable<Node> name) => facts.OwnFunctions.Contains(Join(name));

    /// <summary>Whether the expression can use an operator that comes neither with PostgreSQL nor with an extension.</summary>
    internal bool HasOwnOperator(A_Expr operation) => operation.Name[^1].String.Sval.Contains("BETWEEN", StringComparison.Ordinal)
        ? Comparisons.Any(facts.OwnOperators.Contains)
        : facts.OwnOperators.Contains(Join(operation.Name));

    internal bool HasOwnEquality => facts.OwnOperators.Contains("=");

    /// <summary>Whether PostgreSQL can choose a cast that comes neither with it nor with an extension.</summary>
    internal bool HasOwnCasts => facts.OwnCasts.Count > 0;

    /// <summary>Whether PostgreSQL can compare the values of a column with code that comes neither with it nor with an extension.</summary>
    internal bool HasOwnClasses => facts.OwnClasses.Count > 0;

    /// <summary>Whether an operator class, which chooses the functions that compare values, comes with PostgreSQL or an extension.</summary>
    internal bool IsKnownClass(RepeatedField<Node> name) =>
        name.Count == 0 || BuiltInNames.IsIn(name, BuiltInClasses) || facts.ExtensionClasses.Any(found => ExtensionClasses.Contains(found.Name) && found.IsMeantBy(name));

    private static string Join(IEnumerable<Node> name) => string.Join('.', name.Select(static part => part.String.Sval));

    /// <summary>Finds a type of the database. PostgreSQL looks for a built-in one first, so no new type hides it.</summary>
    private ExistingType? FindExisting(RepeatedField<Node> name) => facts.Types.FirstOrDefault(type =>
        type.IsMeantBy(name) && (name.Count > 1 || type.Kind == TypeKind.BuiltIn || !forms.ContainsKey(type.Name)));

    private ExistingTable? FindExisting(RangeVar name) => name.Schemaname.Length > 0
        ? facts.Tables.FirstOrDefault(table => table.Schema == name.Schemaname && table.Name == name.Relname)
        : facts.Tables.FirstOrDefault(table => table.IsVisible && table.Name == name.Relname && !forms.ContainsKey(table.Name));

    /// <summary>Writes a name as in SQL, with quotes where they are needed.</summary>
    internal static string Show(RangeVar name) =>
        string.Join('.', new[] { name.Schemaname, name.Relname }.Where(static part => part.Length > 0).Select(PgIdentifier.Quote));

    internal static string Show(RepeatedField<Node> parts) =>
        string.Join('.', parts.Select(static part => PgIdentifier.Quote(part.String.Sval)));
}
