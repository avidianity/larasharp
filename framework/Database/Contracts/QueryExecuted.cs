namespace Larasharp.Framework.Database.Contracts;

/// <summary>Metadata emitted after a database query executes. Parameter values are intentionally omitted.</summary>
public sealed record QueryExecuted(
    string ConnectionName,
    string DriverName,
    string Sql,
    int ParameterCount,
    TimeSpan Duration,
    bool Succeeded,
    Exception? Exception = null);
