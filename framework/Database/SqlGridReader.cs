using Larasharp.Framework.Database.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Database;

/// <summary>Reads sequential result sets from a multi-statement query in a single round-trip.</summary>
public sealed class SqlGridReader
{
    private readonly DbDataReader reader;
    private bool started;
    private bool consumed;

    internal SqlGridReader(DbDataReader reader) => this.reader = reader;

    public async Task<IReadOnlyList<T>> ReadAsync<T>(Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return await AdvanceResultAsync(cancellationToken).ConfigureAwait(false)
            ? await SqlCommandExecutor.ReadRowsAsync(reader, map, cancellationToken).ConfigureAwait(false)
            : [];
    }

    public Task<IReadOnlyList<T>> ReadAsync<T>(CancellationToken cancellationToken = default) where T : ISqlRow<T> =>
        ReadAsync(T.Read, cancellationToken);

    public async Task<T?> ReadFirstOrDefaultAsync<T>(Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        return await AdvanceResultAsync(cancellationToken).ConfigureAwait(false)
            ? await SqlCommandExecutor.ReadFirstOrDefaultAsync(reader, map, cancellationToken).ConfigureAwait(false)
            : default;
    }

    public Task<T?> ReadFirstOrDefaultAsync<T>(CancellationToken cancellationToken = default) where T : ISqlRow<T> =>
        ReadFirstOrDefaultAsync(T.Read, cancellationToken);

    public async Task<T> ReadSingleAsync<T>(Func<DbDataReader, T> map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (!await AdvanceResultAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Query returned no result set.");
        return await SqlCommandExecutor.ReadSingleAsync(reader, map, cancellationToken).ConfigureAwait(false);
    }

    public Task<T> ReadSingleAsync<T>(CancellationToken cancellationToken = default) where T : ISqlRow<T> =>
        ReadSingleAsync(T.Read, cancellationToken);

    public async Task<T?> ReadScalarAsync<T>(CancellationToken cancellationToken = default)
    {
        if (!await AdvanceResultAsync(cancellationToken).ConfigureAwait(false))
            return default;
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return default;
        var value = reader.GetValue(0);
        return value is null or DBNull ? default : (T)value;
    }

    private async Task<bool> AdvanceResultAsync(CancellationToken cancellationToken)
    {
        if (consumed)
            return false;
        if (!started)
        {
            started = true;
            return true;
        }
        if (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
            return true;
        consumed = true;
        return false;
    }
}
