using Google.Protobuf.Collections;
using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Something that the checked database has.</summary>
/// <param name="Schema">Its schema.</param>
/// <param name="Name">Its name.</param>
/// <param name="IsVisible">Whether its name without a schema means this object.</param>
internal record ExistingName(string Schema, string Name, bool IsVisible)
{
    /// <summary>Whether a name in SQL means this object, when no pending migration hides it.</summary>
    internal bool IsMeantBy(RepeatedField<Node> name) => name.Count switch
    {
        1 => IsVisible && Name == name[0].String.Sval,
        2 => Schema == name[0].String.Sval && Name == name[1].String.Sval,
        _ => false,
    };
}
