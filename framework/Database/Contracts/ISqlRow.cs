using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>Compile-time, reflection-free row mapper and schema contract for raw SQL queries.</summary>
public interface ISqlRow<out TSelf> where TSelf : ISqlRow<TSelf>
{
    static abstract TSelf Read(DbDataReader reader);
    static abstract IReadOnlyList<SqlColumnExpectation> Columns { get; }
}
