using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Tests.Support.Database;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

public sealed class DatabaseRuleCheckerTests
{
    private static string? Admin => Environment.GetEnvironmentVariable("TEST_DATABASE_URL");
    public static bool Configured => !string.IsNullOrEmpty(Admin);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void BuildsParameterizedSqlHandlesNullClausesAndRejectsUnsafeIdentifiers()
    {
        var query = new DatabaseRuleQuery(
            "public.users",
            "email",
            "ada@example.com",
            IgnoreValue: 7,
            IgnoreColumn: "id",
            Clauses:
            [
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "tenant_id", 3),
                new DatabaseRuleClause(DatabaseRuleClauseKind.NotEquals, "role", "guest"),
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "deleted_at", null),
                new DatabaseRuleClause(DatabaseRuleClauseKind.NotEquals, "verified_at", null),
            ]);

        var (sql, parameters) = Build(query).Render(new PostgresDatabaseDriver());
        Assert.Equal(
            "SELECT EXISTS (SELECT 1 FROM \"public\".\"users\" WHERE \"email\" = $1 and \"id\" <> $2 and \"tenant_id\" = $3 and \"role\" <> $4 and \"deleted_at\" IS NULL and \"verified_at\" IS NOT NULL)",
            sql);
        Assert.Equal(
            [
                new SqlParameter("ada@example.com", null, "unknown"),
                new SqlParameter("7", null, "unknown"),
                new SqlParameter("3", null, "unknown"),
                new SqlParameter("guest", null, "unknown"),
            ],
            parameters);

        Assert.Throws<ArgumentException>(() => Build(new DatabaseRuleQuery("users; DROP TABLE users", "email", "a")));
        Assert.Throws<ArgumentException>(() => Build(new DatabaseRuleQuery("users", "email; --", "a")));
    }

    private static SqlQuery Build(DatabaseRuleQuery query) => PostgresLookup.Build(DatabaseRuleChecker.ToLookup(query));

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task EvaluatesTypedColumnsNullClausesExtraConditionsAndWriteRoutingAgainstPostgres() => TemplateDatabase.RunAsync(Admin!, async database =>
    {
        var source = NpgsqlDataSource.Create(database);
        await using var sourceLifetime = source.ConfigureAwait(true);
        var db = new DatabaseConnection("default", new PostgresDatabaseDriver(), source, ownsSources: false);
        await using var dbLifetime = db.ConfigureAwait(true);
        var extId = Guid.Parse("550e8400-e29b-41d4-a716-446655440000");

        await SeedSchemaAsync(db, extId).ConfigureAwait(true);

        var services = new ServiceCollection();
        new ValidationServiceProvider().Register(services);
        services.AddScoped<IDatabaseConnection>(_ => db);
        services.AddScoped<IDatabaseRuleChecker, DatabaseRuleChecker>();
        services.AddRequestValidator<AccountUpdatePayload>(new AccountUpdateValidator());
        var provider = services.BuildServiceProvider();
        await using var providerLifetime = provider.ConfigureAwait(true);

        await VerifyTypedAndNullRulesAsync(provider, extId).ConfigureAwait(true);
        await VerifyDynamicTypedColumnsAndGuardRailsAsync(provider, extId).ConfigureAwait(true);
        await VerifyCastErrorsEnumsDatesAndSavepointsAsync(db, provider).ConfigureAwait(true);
        await VerifyTransactionVisibilityAndWriteRoutingAsync(db, provider).ConfigureAwait(true);
    }, Token);

    private static Task<int> SeedSchemaAsync(DatabaseConnection db, Guid extId) =>
        db.ExecuteAsync(SqlQuery.Raw($"""
            CREATE TABLE accounts (
                id INT PRIMARY KEY,
                external_id UUID NOT NULL,
                code TEXT NOT NULL,
                email TEXT NOT NULL,
                tenant_id INT NOT NULL,
                status INT NOT NULL,
                role TEXT NOT NULL,
                birth_date DATE NULL,
                verified_at TIMESTAMPTZ NULL,
                deleted_at TIMESTAMPTZ NULL
            );
            INSERT INTO accounts VALUES
                (1, '{extId:D}', '123', 'ada@example.com', 10, 1, 'admin', '1990-05-10', NOW(), NULL),
                (2, '550e8400-e29b-41d4-a716-446655440001', '456', 'ghost@example.com', 10, 2, 'member', '1991-06-11', NULL, NOW());
            """), Token);

    private static async Task VerifyTypedAndNullRulesAsync(IServiceProvider provider, Guid extId)
    {
        var runner = provider.GetRequiredService<IRequestValidator>();
        Assert.Empty(await runner.ValidateAsync(new AccountUpdatePayload("ada@example.com", "ada@example.com", "fresh@example.com", extId.ToString("D")), Token).ConfigureAwait(true));

        var failed = await runner.ValidateAsync(new AccountUpdatePayload("ghost@example.com", "ada@example.com", "ada@example.com", "junk"), Token).ConfigureAwait(true);
        Assert.True(failed.ContainsKey("existing_email"));
        Assert.True(failed.ContainsKey("new_email"));
        Assert.False(failed.ContainsKey("self_email"));
        Assert.Single(failed["external_id"]);
    }

    private static async Task VerifyDynamicTypedColumnsAndGuardRailsAsync(IServiceProvider provider, Guid extId)
    {
        var ok = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "1",
                ["external_id"] = extId.ToString("D"),
                ["code"] = "123",
                ["email"] = "ada@example.com",
            },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
            {
                ["id"] = "exists:accounts,id",
                ["external_id"] = "uuid|exists:accounts,external_id",
                ["code"] = "unique:accounts,code,123,code",
                ["email"] = "exists:accounts,email,tenant_id,10,role,!guest,deleted_at,NULL,verified_at,NOT_NULL|unique:accounts,email,1,id,tenant_id,10,deleted_at,NULL",
            },
            services: provider).CheckAsync(Token).ConfigureAwait(true);
        Assert.False(ok.Fails);

        var badTypes = await DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "not-an-int",
                ["overflow_id"] = "999999999999999999999",
                ["nul_email"] = "ada\0@example.com",
                ["list_val"] = new List<string> { "ada@example.com" },
            },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal)
            {
                ["id"] = "exists:accounts,id",
                ["overflow_id"] = "exists:accounts,id",
                ["nul_email"] = "exists:accounts,email",
                ["list_val"] = "exists:accounts,email",
            },
            services: provider).CheckAsync(Token).ConfigureAwait(true);
        Assert.True(badTypes.Fails);
        Assert.Equal(4, badTypes.Errors.Count);
    }

    private static async Task VerifyCastErrorsEnumsDatesAndSavepointsAsync(DatabaseConnection db, IServiceProvider provider)
    {
        var checker = provider.GetRequiredService<IDatabaseRuleChecker>();

        // N1: invalid ignore value and invalid clause value rethrow instead of failing open on unique
        await Assert.ThrowsAsync<PostgresException>(() => CheckEmailRuleAsync(provider, "unique:accounts,email,abc")).ConfigureAwait(true);
        await Assert.ThrowsAsync<PostgresException>(() => CheckEmailRuleAsync(provider, [Rule.Unique("accounts", "email").Ignore("99999999999")])).ConfigureAwait(true);
        await Assert.ThrowsAsync<PostgresException>(() => CheckEmailRuleAsync(provider, "unique:accounts,email,NULL,id,status,abc")).ConfigureAwait(true);

        // N1: enum clause formats underlying integer value and detects existing duplicate
        var enumDup = await CheckEmailRuleAsync(provider, [Rule.Unique("accounts", "email").Where("status", AccountStatus.Active)]).ConfigureAwait(true);
        Assert.True(enumDup.Fails);

        // N2: cast failure inside TransactionAsync rolls back savepoint only; outer transaction stays healthy
        await db.TransactionAsync(async _ =>
        {
            Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("accounts", "id", "junk"), Token).ConfigureAwait(true));
            Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), Token).ConfigureAwait(true));
        }, cancellationToken: Token).ConfigureAwait(true);

        // N3: junk, out-of-range, invalid timezone displacement (22009), and unknown timezone (22023) on DATE/TIMESTAMPTZ return false cleanly
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("accounts", "birth_date", "junk"), Token).ConfigureAwait(true));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("accounts", "birth_date", "2020-02-31"), Token).ConfigureAwait(true));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("accounts", "verified_at", "junk"), Token).ConfigureAwait(true));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("accounts", "verified_at", "2020-02-31T00:00:00Z"), Token).ConfigureAwait(true));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("accounts", "verified_at", "2020-01-01 00:00:00+99:00"), Token).ConfigureAwait(true));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("accounts", "verified_at", "2020-01-01 00:00:00 Foo/Bar"), Token).ConfigureAwait(true));
    }

    private static Task<ValidationResult> CheckEmailRuleAsync(IServiceProvider provider, RuleSpec rule) =>
        DynamicValidator.Make(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["email"] = "ada@example.com" },
            new Dictionary<string, RuleSpec>(StringComparer.Ordinal) { ["email"] = rule },
            services: provider).CheckAsync(Token);

    private static async Task VerifyTransactionVisibilityAndWriteRoutingAsync(DatabaseConnection db, IServiceProvider provider)
    {
        var checker = provider.GetRequiredService<IDatabaseRuleChecker>();
        await db.TransactionAsync(async _ =>
        {
            await db.ExecuteAsync(SqlQuery.Raw(
                "INSERT INTO accounts VALUES (99, '550e8400-e29b-41d4-a716-446655440099', '999', 'tx@example.com', 10, 1, 'admin', '1995-01-01', NOW(), NULL)"), Token).ConfigureAwait(true);
            Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("accounts", "email", "tx@example.com"), Token).ConfigureAwait(true));
        }, cancellationToken: Token).ConfigureAwait(true);

        var writeCalled = false;
        var spy = new WriteSpyConnection(db, () => writeCalled = true);
        await using var spyLifetime = spy.ConfigureAwait(true);
        var spyChecker = new DatabaseRuleChecker(spy);
        Assert.True(await spyChecker.ExistsAsync(new DatabaseRuleQuery("accounts", "email", "tx@example.com"), Token).ConfigureAwait(true));
        Assert.True(writeCalled);
    }

    private enum AccountStatus
    {
        Active = 1,
        Inactive = 2,
    }

    private sealed record AccountUpdatePayload(string ExistingEmail, string SelfEmail, string NewEmail, string ExternalId);

    private sealed class AccountUpdateValidator : Validator<AccountUpdatePayload>
    {
        protected override void Rules(RuleBuilder<AccountUpdatePayload> rules) =>
            rules.Field(x => x.ExistingEmail, [Rule.Exists("accounts", "email").Where("tenant_id", 10).WhereNot("role", "guest").WhereNot("verified_at", null).Where("deleted_at", null)])
                .Field(x => x.SelfEmail, [Rule.Unique("accounts", "email").Ignore(1).WithoutTrashed()])
                .Field(x => x.NewEmail, [Rule.Unique("accounts", "email").Where("tenant_id", 10).Where("deleted_at", null)])
                .Field(x => x.ExternalId, "uuid|exists:accounts,external_id");
    }

    private sealed class WriteSpyConnection(IDatabaseConnection inner, Action onWrite) : IDatabaseConnection
    {
        public string Name => inner.Name;
        public IDatabaseDriver Driver => inner.Driver;
        public System.Data.Common.DbDataSource WriteSource => inner.WriteSource;
        public System.Data.Common.DbDataSource ReadSource => inner.ReadSource;
        public IDatabaseConnection OnWrite() { onWrite(); return inner.OnWrite(); }
        public Task<int> ExecuteAsync(SqlQuery query, CancellationToken cancellationToken = default) => inner.ExecuteAsync(query, cancellationToken);
        public Task<T?> ScalarAsync<T>(SqlQuery query, CancellationToken cancellationToken = default) => inner.ScalarAsync<T>(query, cancellationToken);
        public Task<bool> ExistsAsync(SqlQuery query, CancellationToken cancellationToken = default) => inner.ExistsAsync(query, cancellationToken);
        public Task<IReadOnlyList<T>> QueryAsync<T>(SqlQuery query, Func<System.Data.Common.DbDataReader, T> map, CancellationToken cancellationToken = default) => inner.QueryAsync(query, map, cancellationToken);
        public Task<T> QueryFirstAsync<T>(SqlQuery query, Func<System.Data.Common.DbDataReader, T> map, CancellationToken cancellationToken = default) => inner.QueryFirstAsync(query, map, cancellationToken);
        public Task<T?> QueryFirstOrDefaultAsync<T>(SqlQuery query, Func<System.Data.Common.DbDataReader, T> map, CancellationToken cancellationToken = default) => inner.QueryFirstOrDefaultAsync(query, map, cancellationToken);
        public Task<T> QuerySingleAsync<T>(SqlQuery query, Func<System.Data.Common.DbDataReader, T> map, CancellationToken cancellationToken = default) => inner.QuerySingleAsync(query, map, cancellationToken);
        public Task<T?> QuerySingleOrDefaultAsync<T>(SqlQuery query, Func<System.Data.Common.DbDataReader, T> map, CancellationToken cancellationToken = default) => inner.QuerySingleOrDefaultAsync(query, map, cancellationToken);
        public Task<T> QueryMultipleAsync<T>(SqlQuery query, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default) => inner.QueryMultipleAsync(query, read, cancellationToken);
        public Task<T> QueryMultipleAsync<T>(IReadOnlyList<SqlQuery> queries, Func<SqlGridReader, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default) => inner.QueryMultipleAsync(queries, read, cancellationToken);
        public IAsyncEnumerable<T> StreamAsync<T>(SqlQuery query, Func<System.Data.Common.DbDataReader, T> map, CancellationToken cancellationToken = default) => inner.StreamAsync(query, map, cancellationToken);
        public Task<int[]> ExecuteBatchAsync(IReadOnlyList<SqlQuery> queries, CancellationToken cancellationToken = default) => inner.ExecuteBatchAsync(queries, cancellationToken);
        public Task<int> ExecuteFileAsync(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => inner.ExecuteFileAsync(name, parameters, cancellationToken);
        public Task<T?> ScalarFileAsync<T>(string name, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => inner.ScalarFileAsync<T>(name, parameters, cancellationToken);
        public Task<IReadOnlyList<T>> QueryFileAsync<T>(string name, Func<System.Data.Common.DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => inner.QueryFileAsync(name, map, parameters, cancellationToken);
        public Task<T?> QueryFileFirstOrDefaultAsync<T>(string name, Func<System.Data.Common.DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => inner.QueryFileFirstOrDefaultAsync(name, map, parameters, cancellationToken);
        public Task<T> QueryFileSingleAsync<T>(string name, Func<System.Data.Common.DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => inner.QueryFileSingleAsync(name, map, parameters, cancellationToken);
        public IAsyncEnumerable<T> StreamFileAsync<T>(string name, Func<System.Data.Common.DbDataReader, T> map, IReadOnlyList<(string Name, object? Value)>? parameters = null, CancellationToken cancellationToken = default) => inner.StreamFileAsync(name, map, parameters, cancellationToken);
        public Task TransactionAsync(Func<DatabaseTransaction, Task> work, TransactionOptions? options = null, CancellationToken cancellationToken = default) => inner.TransactionAsync(work, options, cancellationToken);
        public Task<T> TransactionAsync<T>(Func<DatabaseTransaction, Task<T>> work, TransactionOptions? options = null, CancellationToken cancellationToken = default) => inner.TransactionAsync(work, options, cancellationToken);
        public Task<T> WithContextAsync<T>(DatabaseSessionContext context, Func<IDatabaseConnection, Task<T>> work, CancellationToken cancellationToken = default) => inner.WithContextAsync(context, work, cancellationToken);
        public Task<T> WithRawConnectionAsync<T>(Func<System.Data.Common.DbConnection, System.Data.Common.DbTransaction?, CancellationToken, Task<T>> work, bool useReadReplica = false, CancellationToken cancellationToken = default) => inner.WithRawConnectionAsync(work, useReadReplica, cancellationToken);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
