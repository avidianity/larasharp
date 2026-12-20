using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Database;

/// <summary>
/// Interpolated string handler that captures SQL literals and turns interpolated values into bound parameters.
/// Nested <see cref="SqlQuery"/> values are spliced in safely without losing parameter boundaries.
/// </summary>
[InterpolatedStringHandler]
public ref struct SqlQueryBuilder
{
    private readonly List<SqlQuery.Part> parts;

    public SqlQueryBuilder(int literalLength, int formattedCount) =>
        parts = new List<SqlQuery.Part>((formattedCount * 2) + (literalLength > 0 ? 1 : 0));

    public void AppendLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > 0)
            parts.Add(SqlQuery.Part.Raw(value));
    }

    public void AppendFormatted(SqlQuery value)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (var part in value.Parts)
            parts.Add(part);
    }

    public void AppendFormatted<T>(T value) =>
        parts.Add(SqlQuery.Part.Parameter(value));

    internal SqlQuery Build() => SqlQuery.Create(parts);
}
