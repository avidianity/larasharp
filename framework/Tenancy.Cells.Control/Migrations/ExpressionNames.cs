using Google.Protobuf;
using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Describes a part of an expression in the words of SQL.</summary>
internal static class ExpressionNames
{
    private static readonly FrozenDictionary<Type, string> Names = new Dictionary<Type, string>
    {
        [typeof(SubLink)] = "a subquery",
        [typeof(RangeSubselect)] = "a subquery",
        [typeof(SortBy)] = "'order by' in a function",
        [typeof(WindowDef)] = "a window with 'over'",
        [typeof(WithClause)] = "'with'",
        [typeof(JoinExpr)] = "'join'",
        [typeof(Alias)] = "another name for a table",
        [typeof(RangeFunction)] = "a function after 'from'",
        [typeof(ParamRef)] = "a parameter such as '$1'",
        [typeof(XmlExpr)] = "an XML expression",
        [typeof(XmlSerialize)] = "an XML expression",
    }.ToFrozenDictionary();

    internal static string Describe(IMessage part) => Names.GetValueOrDefault(part.GetType()) ?? DescribeOther(part.Descriptor.Name);

    private static string DescribeOther(string name) =>
        name.StartsWith("Json", StringComparison.Ordinal) ? "a JSON expression with its own syntax" : $"an expression of the kind {name}";
}
