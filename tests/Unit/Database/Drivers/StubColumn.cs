using System.Data.Common;

namespace Larasharp.Tests.Unit.Database.Drivers;

/// <summary>A result column as a database describes it.</summary>
internal sealed class StubColumn : DbColumn
{
    internal StubColumn(string name, Type? type, string typeName, string? table = "items")
    {
        ColumnName = name;
        DataType = type;
        DataTypeName = typeName;
        BaseTableName = table;
    }
}
