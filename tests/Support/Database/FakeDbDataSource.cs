using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Support.Database;

internal sealed class FakeDbDataSource(string label, bool canCreateBatch = true) : DbDataSource
{
    public string Label { get; } = label;
    public List<string> ExecutedSql { get; } = [];
    public List<IReadOnlyList<object?>> ExecutedParameters { get; } = [];
    public Func<string, IReadOnlyList<object?>>? RowsProvider { get; set; }
    public Func<string, DbDataReader>? ReaderProvider { get; set; }
    public Func<string, object?>? ScalarProvider { get; set; }
    public Func<string, Exception?>? FailureProvider { get; set; }
    public bool SupportsSavepoints { get; set; } = true;
    public Func<Exception>? DisposeFailure { get; set; }
    public bool Disposed { get; private set; }
    public int CreatedConnections { get; private set; }
    public int DisposedConnections { get; private set; }
    public int CreatedCommands { get; private set; }
    public int DisposedCommands { get; private set; }

    public override string ConnectionString => $"Fake={Label}";

    protected override DbConnection CreateDbConnection()
    {
        CreatedConnections++;
        return new FakeConnection(this, canCreateBatch);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Disposed = true;
        base.Dispose(disposing);
    }

    protected override ValueTask DisposeAsyncCore()
    {
        Disposed = true;
        if (DisposeFailure?.Invoke() is { } failure)
            return ValueTask.FromException(failure);
        return base.DisposeAsyncCore();
    }

    internal sealed class FakeDriver(Func<DatabaseConnectionOptions, bool, FakeDbDataSource> factory, IDatabaseMigrationDialect? migrations = null) : IDatabaseDriver
    {
        public string Name => "fake";
        public IDatabaseMigrationDialect Migrations => migrations ?? throw new NotSupportedException();
        public DatabaseConnectionOptions ReadSettings(Env env, string connection, string basePath) =>
            new FakeConnectionOptions(connection, HasReader: env.OptionalString("DB_READ_HOSTS") is not null);

        public bool FailedStatementAbortsTransaction => false;
        public SqlQuery ListTables => throw new NotSupportedException();
        public StoreReach ReachOf(DatabaseConnectionOptions options) => StoreReach.Process;
        public Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken) => throw new NotSupportedException();
        public SqlQuery ReadAsText(string schema, string table) => throw new NotSupportedException();
        public string? ColumnProblem(DbColumn column, Type? expected) =>
            expected is null || column.DataType == expected ? null : $"Column '{column.ColumnName}' expected {expected.Name}.";
        public List<DatabaseSessionContext?> ContextHistory { get; } = [];
        public DatabaseSessionContext? CurrentContext { get; set; }
        public Func<Exception, bool>? TransientPredicate { get; set; }

        public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false) =>
            factory(options, useReadReplica);

        public string FormatParameter(int index) => $"@p{index}";

        public void BindParameter(DbParameter parameter, int index, object? value)
        {
            parameter.ParameterName = FormatParameter(index);
            parameter.Value = value ?? DBNull.Value;
        }

        public string QuoteIdentifier(string identifier) => $"\"{identifier}\"";

        public bool IsTransientFailure(Exception exception) => TransientPredicate?.Invoke(exception) ?? false;

        public Task ApplySessionContextAsync(DbConnection connection, DbTransaction transaction, DatabaseSessionContext? context, CancellationToken cancellationToken = default)
        {
            CurrentContext = context;
            ContextHistory.Add(context);
            return Task.CompletedTask;
        }

        public Task<DatabaseSessionContext?> ReadSessionContextAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken = default) =>
            Task.FromResult(CurrentContext);
    }

    private sealed class FakeConnection(FakeDbDataSource source, bool canCreateBatch) : DbConnection
    {
        private ConnectionState state = ConnectionState.Closed;
        private bool connectionDisposed;

        [AllowNull]
        public override string ConnectionString { get; set; } = source.ConnectionString;
        public override string Database => source.Label;
        public override string DataSource => source.Label;
        public override string ServerVersion => "1.0";
        public override ConnectionState State => state;
        public override bool CanCreateBatch => canCreateBatch;

        public override void Open() => state = ConnectionState.Open;
        public override void Close() => state = ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new FakeTransaction(this, isolationLevel, source.SupportsSavepoints);
        protected override DbCommand CreateDbCommand()
        {
            source.CreatedCommands++;
            return new FakeCommand(source, this);
        }
        protected override DbBatch CreateDbBatch() => new FakeBatch(source);

        protected override void Dispose(bool disposing)
        {
            if (disposing && !connectionDisposed)
            {
                connectionDisposed = true;
                source.DisposedConnections++;
            }
            base.Dispose(disposing);
        }
    }

    private sealed class FakeTransaction(DbConnection connection, IsolationLevel isolationLevel, bool supportsSavepoints) : DbTransaction
    {
        private bool finished;
        public override IsolationLevel IsolationLevel => isolationLevel;
        protected override DbConnection? DbConnection => finished ? null : connection;
        public override bool SupportsSavepoints => supportsSavepoints;
        public override void Commit() => finished = true;
        public override void Rollback() => finished = true;
        public override void Save(string savepointName) { }
        public override void Release(string savepointName) { }
        public override void Rollback(string savepointName) { }
    }

    private sealed class FakeCommand(FakeDbDataSource source, DbConnection connection) : DbCommand
    {
        private readonly FakeParameterCollection parameters = new();
        private bool commandDisposed;

        [AllowNull]
        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; } = CommandType.Text;
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbParameterCollection DbParameterCollection => parameters;
        protected override DbTransaction? DbTransaction { get; set; }

        public override void Cancel() { }
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeParameter();

        public override int ExecuteNonQuery()
        {
            Record();
            return 1;
        }

        public override object? ExecuteScalar()
        {
            Record();
            return source.ScalarProvider?.Invoke(CommandText) ?? 1;
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            Record();
            if (source.ReaderProvider?.Invoke(CommandText) is { } custom)
                return custom;
            var rows = source.RowsProvider?.Invoke(CommandText) ?? [];
            return new FakeReader(rows);
        }

        private void Record()
        {
            source.ExecutedSql.Add(CommandText);
            source.ExecutedParameters.Add(parameters.Values);
            if (source.FailureProvider?.Invoke(CommandText) is { } failure)
                throw failure;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !commandDisposed)
            {
                commandDisposed = true;
                source.DisposedCommands++;
            }
            base.Dispose(disposing);
        }
    }

    private sealed class FakeBatch(FakeDbDataSource source) : DbBatch
    {
        private readonly FakeBatchCommandCollection commands = new();
        public override int Timeout { get; set; }
        protected override DbBatchCommandCollection DbBatchCommands => commands;
        protected override DbConnection? DbConnection { get; set; }
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override void Prepare() { }
        public override Task PrepareAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        protected override DbBatchCommand CreateDbBatchCommand() => new FakeBatchCommand();

        public override int ExecuteNonQuery()
        {
            var total = 0;
            foreach (FakeBatchCommand command in commands)
            {
                source.ExecutedSql.Add(command.CommandText);
                source.ExecutedParameters.Add(command.Values);
                if (source.FailureProvider?.Invoke(command.CommandText) is { } failure)
                    throw failure;
                command.SetAffected(1);
                total++;
            }
            return total;
        }

        public override Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken = default) => Task.FromResult(ExecuteNonQuery());
        public override object? ExecuteScalar() => throw new NotSupportedException();
        public override Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            var summary = string.Join(";\n", commands.Cast<FakeBatchCommand>().Select(c => c.CommandText));
            source.ExecutedSql.Add(summary);
            if (source.FailureProvider?.Invoke(summary) is { } failure)
                throw failure;
            if (source.ReaderProvider?.Invoke(summary) is { } reader)
                return reader;
            return new FakeReader([]);
        }
        protected override Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken = default) => Task.FromResult(ExecuteDbDataReader(behavior));
    }

    private sealed class FakeBatchCommand : DbBatchCommand
    {
        private readonly FakeParameterCollection parameters = new();
        private int affected;
        public override string CommandText { get; set; } = "";
        public override CommandType CommandType { get; set; } = CommandType.Text;
        public override int RecordsAffected => affected;
        protected override DbParameterCollection DbParameterCollection => parameters;
        public IReadOnlyList<object?> Values => parameters.Values;
        public override bool CanCreateParameter => true;
        public override DbParameter CreateParameter() => new FakeParameter();
        public void SetAffected(int count) => affected = count;
    }

    private sealed class FakeBatchCommandCollection : DbBatchCommandCollection
    {
        private readonly List<DbBatchCommand> items = [];
        public override int Count => items.Count;
        public override bool IsReadOnly => false;
        public override void Add(DbBatchCommand item) => items.Add(item);
        public override void Clear() => items.Clear();
        public override bool Contains(DbBatchCommand item) => items.Contains(item);
        public override void CopyTo(DbBatchCommand[] array, int arrayIndex) => items.CopyTo(array, arrayIndex);
        public override IEnumerator<DbBatchCommand> GetEnumerator() => items.GetEnumerator();
        public override int IndexOf(DbBatchCommand item) => items.IndexOf(item);
        public override void Insert(int index, DbBatchCommand item) => items.Insert(index, item);
        public override bool Remove(DbBatchCommand item) => items.Remove(item);
        public override void RemoveAt(int index) => items.RemoveAt(index);
        protected override DbBatchCommand GetBatchCommand(int index) => items[index];
        protected override void SetBatchCommand(int index, DbBatchCommand batchCommand) => items[index] = batchCommand;
    }

    private sealed class FakeParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; } = true;
        [AllowNull]
        public override string ParameterName { get; set; } = "";
        public override int Size { get; set; }
        [AllowNull]
        public override string SourceColumn { get; set; } = "";
        public override bool SourceColumnNullMapping { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class FakeParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> items = [];
        public IReadOnlyList<object?> Values => items.Select(item => item.Value).ToArray();
        public override int Count => items.Count;
        public override object SyncRoot => items;
        public override int Add(object value) { items.Add((DbParameter)value); return items.Count - 1; }
        public override void AddRange(Array values) { foreach (DbParameter item in values) items.Add(item); }
        public override void Clear() => items.Clear();
        public override bool Contains(object value) => items.Contains((DbParameter)value);
        public override bool Contains(string value) => items.Any(item => item.ParameterName == value);
        public override void CopyTo(Array array, int index) => ((ICollection)items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => items.GetEnumerator();
        public override int IndexOf(object value) => items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => items.FindIndex(item => item.ParameterName == parameterName);
        public override void Insert(int index, object value) => items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => items.RemoveAt(IndexOf(parameterName));
        protected override DbParameter GetParameter(int index) => items[index];
        protected override DbParameter GetParameter(string parameterName) => items[IndexOf(parameterName)];
        protected override void SetParameter(int index, DbParameter value) => items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => items[IndexOf(parameterName)] = value;
    }

    private sealed class FakeReader(IReadOnlyList<object?> rows) : DbDataReader, IDbColumnSchemaGenerator
    {
        private int index = -1;
        public System.Collections.ObjectModel.ReadOnlyCollection<DbColumn> GetColumnSchema() =>
            new([new FakeColumn("value", typeof(object), allowNull: true)]);
        public override int FieldCount => 1;
        public override bool HasRows => rows.Count > 0;
        public override bool IsClosed => false;
        public override int RecordsAffected => 0;
        public override int Depth => 0;
        public override object this[int ordinal] => rows[index]!;
        public override object this[string name] => rows[index]!;
        public override bool Read() => ++index < rows.Count;
        public override bool NextResult() => false;
        public override bool IsDBNull(int ordinal) => rows[index] is null or DBNull;
        public override string GetString(int ordinal) => (string)rows[index]!;
        public override int GetInt32(int ordinal) => (int)rows[index]!;
        public override bool GetBoolean(int ordinal) => (bool)rows[index]!;
        public override byte GetByte(int ordinal) => (byte)rows[index]!;
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => 0;
        public override char GetChar(int ordinal) => (char)rows[index]!;
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => 0;
        public override string GetDataTypeName(int ordinal) => "object";
        public override DateTime GetDateTime(int ordinal) => (DateTime)rows[index]!;
        public override decimal GetDecimal(int ordinal) => (decimal)rows[index]!;
        public override double GetDouble(int ordinal) => (double)rows[index]!;
        public override Type GetFieldType(int ordinal) => typeof(object);
        public override float GetFloat(int ordinal) => (float)rows[index]!;
        public override Guid GetGuid(int ordinal) => (Guid)rows[index]!;
        public override short GetInt16(int ordinal) => (short)rows[index]!;
        public override long GetInt64(int ordinal) => (long)rows[index]!;
        public override string GetName(int ordinal) => "value";
        public override int GetOrdinal(string name) => 0;
        public override object GetValue(int ordinal) => rows[index] ?? DBNull.Value;
        public override int GetValues(object[] values) { values[0] = GetValue(0); return 1; }
        public override IEnumerator GetEnumerator() => new DbEnumerator(this);
    }

    private sealed class FakeColumn : DbColumn
    {
        public FakeColumn(string name, Type dataType, bool allowNull)
        {
            ColumnName = name;
            DataType = dataType;
            AllowDBNull = allowNull;
        }
    }
}
