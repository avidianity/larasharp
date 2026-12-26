using Google.Protobuf;
using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Notes the names of new objects, and the new types that hide no domain and no code, so that other statements may use them.</summary>
internal static class NewTypeCheck
{
    private static readonly FrozenSet<string> PlainRangeOptions = BuiltInNames.List("subtype collation multirange_type_name");

    internal static void Add(IMessage statement, CreatedNames created)
    {
        NoteName(statement, created);
        var name = statement switch
        {
            CreateEnumStmt type => CreatedNames.Show(type.TypeName),
            CompositeTypeStmt type when AreKnown(type, created) => CreatedNames.Show(type.Typevar),
            CreateRangeStmt type when IsPlain(type) && AreKnown(type, created) => CreatedNames.Show(type.TypeName),
            _ => null,
        };
        if (name is not null)
            created.AddType(name, statement is CreateEnumStmt);
    }

    private static void NoteName(IMessage statement, CreatedNames created)
    {
        switch (statement)
        {
            case CreateEnumStmt type:
                created.NoteName(type.TypeName);
                break;
            case CreateRangeStmt type:
                created.NoteName(type.TypeName);
                break;
            case CompositeTypeStmt type:
                created.NoteName(type.Typevar);
                break;
            case ViewStmt view:
                created.NoteName(view.View);
                break;
            case CreateSeqStmt sequence:
                created.NoteName(sequence.Sequence);
                break;
        }
    }

    private static bool AreKnown(IMessage type, CreatedNames created) => type.Descendants<TypeName>()
        .Where(static part => part.Names.Count > 0)
        .All(part => ColumnTypes.IsKnown(part, created));

    private static bool IsPlain(CreateRangeStmt type) => type.Params.All(static option => PlainRangeOptions.Contains(option.DefElem.Defname));
}
