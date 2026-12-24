using PgSqlParser;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Names the kinds of PostgreSQL objects in messages.</summary>
internal static partial class SqliteObjectNames
{
    /// <summary>The kinds whose words the parser joins or shortens.</summary>
    private static readonly FrozenDictionary<ObjectType, string> Shortened = new (ObjectType Type, string Words)[]
    {
        (ObjectType.ObjectAmop, "operator of an operator family"),
        (ObjectType.ObjectAmproc, "function of an operator family"),
        (ObjectType.ObjectDefacl, "default privileges"),
        (ObjectType.ObjectDomconstraint, "domain constraint"),
        (ObjectType.ObjectFdw, "foreign data wrapper"),
        (ObjectType.ObjectLargeobject, "large object"),
        (ObjectType.ObjectMatview, "materialized view"),
        (ObjectType.ObjectOpclass, "operator class"),
        (ObjectType.ObjectOpfamily, "operator family"),
        (ObjectType.ObjectParameterAcl, "parameter privileges"),
        (ObjectType.ObjectPublicationNamespace, "publication schema"),
        (ObjectType.ObjectPublicationRel, "publication table"),
        (ObjectType.ObjectStatisticExt, "statistics"),
        (ObjectType.ObjectTabconstraint, "constraint"),
        (ObjectType.ObjectTsconfiguration, "text search configuration"),
        (ObjectType.ObjectTsdictionary, "text search dictionary"),
        (ObjectType.ObjectTsparser, "text search parser"),
        (ObjectType.ObjectTstemplate, "text search template"),
    }.ToFrozenDictionary(static n => n.Type, static n => n.Words);

    /// <summary>Returns the words for a kind of object, such as <c>foreign table</c>.</summary>
    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "The words appear in a sentence.")]
    internal static string Describe(ObjectType type) =>
        Shortened.TryGetValue(type, out var name)
            ? name
            : NextWord().Replace(type.ToString()["Object".Length..], " ").ToLower(CultureInfo.InvariantCulture);

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex NextWord();
}
