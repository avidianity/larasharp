using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Data.Common;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>The connection of one service scope to the database of its tenant. Every use checks that the tenant is still current.</summary>
internal sealed class TenantDatabaseConnection : IDatabaseConnection, IDisposable
{
    private readonly ITenancy tenancy;
    private readonly Tenant tenant;
    private readonly TenantConnections connections;
    private readonly TenantDatabaseHandle handle;
    private readonly bool forceWrite;

    public TenantDatabaseConnection(ITenancy tenancy, TenantScope scope, TenantDatabasePool pool)
    {
        this.tenancy = tenancy;
        tenant = scope.Tenant ?? throw new NoCurrentTenantException();
        connections = pool.Connections;
        handle = new TenantDatabaseHandle(pool, tenant);
    }

    private TenantDatabaseConnection(TenantDatabaseConnection parent)
    {
        tenancy = parent.tenancy;
        tenant = parent.tenant;
        connections = parent.connections;
        handle = parent.handle;
        forceWrite = true;
    }

    public string Name => Inner.Name;
    public IDatabaseDriver Driver => Inner.Driver;
    public DbDataSource WriteSource => Inner.WriteSource;
    public DbDataSource ReadSource => Inner.ReadSource;

    /// <summary>Gets the connection itself, for migrations and seeders.</summary>
    internal DatabaseConnection Owned
    {
        get
        {
            EnsureCurrent();
            return handle.Connection;
        }
    }

    private IDatabaseConnection Inner
    {
        get
        {
            EnsureCurrent();
            return forceWrite ? handle.Connection.OnWrite() : handle.Connection;
        }
    }

    public IDatabaseConnection OnWrite() => forceWrite ? this : new TenantDatabaseConnection(this);

    public Task<int> ExecuteAsync(SqlQuery query, CancellationToken cancellationToken = default) =>
        Named(Inner.ExecuteAsync(query, cancellationToken));

    public Task<T?> ScalarAsync<T>(SqlQuery query, CancellationToken cancellationToken = default) =>
        Named(Inner.ScalarAsync<T>(query, cancellationToken));

    public Task<bool> ExistsAsync(SqlQuery query, CancellationToken cancellationToken = default) =>
        Named(Inner.ExistsAsync(query, cancellationToken));

    public Task<IReadOnlyList<T>> QueryAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Named(Inner.QueryAsync(query, map, cancellationToken));

    public Task<T> QueryFirstAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Named(Inner.QueryFirstAsync(query, map, cancellationToken));

    public Task<T?> QueryFirstOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Named(Inner.QueryFirstOrDefaultAsync(query, map, cancellationToken));

    public Task<T> QuerySingleAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Named(Inner.QuerySingleAsync(query, map, cancellationToken));

    public Task<T?> QuerySingleOrDefaultAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        Named(Inner.QuerySingleOrDefaultAsync(query, map, cancellationToken));

    public Task<T> QueryMultipleAsync<T>(SqlQuery query, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default) =>
        Named(Inner.QueryMultipleAsync(query, read, cancellationToken));

    public Task<T> QueryMultipleAsync<T>(IReadOnlyList<SqlQuery> queries, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default) =>
        Named(Inner.QueryMultipleAsync(queries, read, cancellationToken));

    public IAsyncEnumerable<T> StreamAsync<T>(SqlQuery query, Func<DbDataReader, T> map, CancellationToken cancellationToken = default) =>
        GuardAsync(Inner.StreamAsync(query, map, cancellationToken), cancellationToken);

    public Task<int[]> ExecuteBatchAsync(IReadOnlyList<SqlQuery> queries, CancellationToken cancellationToken = default) =>
        Named(Inner.ExecuteBatchAsync(queries, cancellationToken));

    public Task<int> ExecuteFileAsync(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) =>
        Named(Inner.ExecuteFileAsync(name, parameters, cancellationToken));

    public Task<T?> ScalarFileAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) =>
        Named(Inner.ScalarFileAsync<T>(name, parameters, cancellationToken));

    public Task<IReadOnlyList<T>> QueryFileAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) =>
        Named(Inner.QueryFileAsync(name, map, parameters, cancellationToken));

    public Task<T?> QueryFileFirstOrDefaultAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) =>
        Named(Inner.QueryFileFirstOrDefaultAsync(name, map, parameters, cancellationToken));

    public Task<T> QueryFileSingleAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) =>
        Named(Inner.QueryFileSingleAsync(name, map, parameters, cancellationToken));

    public IAsyncEnumerable<T> StreamFileAsync<T>(string name, Func<DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) =>
        GuardAsync(Inner.StreamFileAsync(name, map, parameters, cancellationToken), cancellationToken);

    public Task TransactionAsync(Func<DatabaseTransaction, Task> work, TransactionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return TransactionAsync(async transaction =>
        {
            await work(transaction).ConfigureAwait(false);
            return true;
        }, options, cancellationToken);
    }

    public Task<T> TransactionAsync<T>(Func<DatabaseTransaction, Task<T>> work, TransactionOptions? options = null, CancellationToken cancellationToken = default) =>
        Named(Inner.TransactionAsync(work, options, cancellationToken));

    public Task<T> WithContextAsync<T>(DatabaseSessionContext context, Func<IDatabaseConnection, Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Named(Inner.WithContextAsync(context, _ => work(this), cancellationToken));
    }

    public Task<T> WithRawConnectionAsync<T>(Func<DbConnection, DbTransaction?, CancellationToken, Task<T>> work, bool useReadReplica = false, CancellationToken cancellationToken = default) =>
        Named(Inner.WithRawConnectionAsync(work, useReadReplica, cancellationToken));

    public void Dispose()
    {
        if (!forceWrite)
            handle.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private void EnsureCurrent()
    {
        var current = tenancy.Current;
        if (current?.Id != tenant.Id)
            throw new TenantScopeMismatchException(tenant.Code, current?.Code);
    }

    private Task<T> Named<T>(Task<T> work) => connections.NameMissingAsync(work, tenant);

    private async IAsyncEnumerable<T> GuardAsync<T>(IAsyncEnumerable<T> rows, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var reader = rows.GetAsyncEnumerator(cancellationToken);
        await using var lifetime = reader.ConfigureAwait(false);
        while (await Named(reader.MoveNextAsync().AsTask()).ConfigureAwait(false))
        {
            EnsureCurrent();
            yield return reader.Current;
        }
    }
}
