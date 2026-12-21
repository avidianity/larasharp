using System.Data;

namespace Larasharp.Framework.Database;

/// <summary>Explicitly typed SQL parameter value carrying optional <see cref="DbType"/> or provider type name.</summary>
public readonly record struct SqlParameter(object? Value, DbType? DbType = null, string? DataTypeName = null);
