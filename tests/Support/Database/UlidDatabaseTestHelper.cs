using FluentValidation;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Validation;
using Larasharp.Framework.Validation.Contracts;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Support.Database;

public static class UlidDatabaseTestHelper
{
    public static async Task<Ulid> VerifyRoundTripAsync<TRow>(
        IDatabaseDriver driver,
        DatabaseConnectionOptions options,
        string createTableSql,
        Func<Ulid, Ulid?, string, TRow> createRow,
        Func<IDatabaseConnection, Ulid, Task> verifyExtra,
        CancellationToken token)
        where TRow : ISqlRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(createRow);
        ArgumentNullException.ThrowIfNull(verifyExtra);
        var drivers = new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { [driver.Name] = driver };
        var manager = new DatabaseManager(drivers, options, AppContext.BaseDirectory);
        await using var lifetime = manager.ConfigureAwait(false);
        var db = manager.Connection();
        await db.ExecuteAsync(SqlQuery.Raw(createTableSql), token).ConfigureAwait(false);

        var id1 = Ulid.New();
        var id2 = Ulid.New();

        await db.ExecuteAsync($"insert into ulid_items (id, parent_id, label) values ({id1}, {(Ulid?)null}, {"first"})", token).ConfigureAwait(false);
        await db.ExecuteAsync($"insert into ulid_items (id, parent_id, label) values ({id2}, {id1}, {"second"})", token).ConfigureAwait(false);

        var stored = await db.ScalarAsync<string>($"select id from ulid_items where id = {id1}", token).ConfigureAwait(false);
        Assert.Equal(id1.ToString(), stored);
        Assert.All(stored!, static ch => Assert.False(char.IsUpper(ch)));

        Assert.Equal(id1, await db.ScalarAsync<Ulid>($"select id from ulid_items where id = {id1}", token).ConfigureAwait(false));
        Assert.Null(await db.ScalarAsync<Ulid?>($"select parent_id from ulid_items where id = {id1}", token).ConfigureAwait(false));
        Assert.Equal(id1, await db.ScalarAsync<Ulid?>($"select parent_id from ulid_items where id = {id2}", token).ConfigureAwait(false));

        var rows = await db.QueryAsync<TRow>($"select id, parent_id, label from ulid_items order by id", token).ConfigureAwait(false);
        Assert.Equal(2, rows.Count);
        Assert.Equal(createRow(id1, null, "first"), rows[0]);
        Assert.Equal(createRow(id2, id1, "second"), rows[1]);

        var manual = await db.QueryAsync(
            $"select id, parent_id from ulid_items order by id",
            static reader => (
                Id: reader.Get<Ulid>(0),
                NamedId: reader.Get<Ulid>("id"),
                ParentNullable: reader.GetNullable<Ulid>("parent_id"),
                ParentGeneric: reader.Get<Ulid?>(1)),
            token).ConfigureAwait(false);
        Assert.Equal(2, manual.Count);
        Assert.Null(manual[0].ParentNullable);
        Assert.Null(manual[0].ParentGeneric);
        Assert.Equal(id2, manual[1].Id);
        Assert.Equal(id2, manual[1].NamedId);
        Assert.Equal(id1, manual[1].ParentNullable);
        Assert.Equal(id1, manual[1].ParentGeneric);

        await verifyExtra(db, id1).ConfigureAwait(false);

        await VerifyDatabaseRulesAsync(db, manager, id1, id2, token).ConfigureAwait(false);
        return id1;
    }

    private static async Task VerifyDatabaseRulesAsync(
        IDatabaseConnection db,
        DatabaseManager manager,
        Ulid id1,
        Ulid id2,
        CancellationToken token)
    {
        var checker = new DatabaseRuleChecker(db, manager);
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("ulid_items", "id", id1, null, null, null, null), token).ConfigureAwait(false));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("ulid_items", "id", Ulid.New(), null, null, null, null), token).ConfigureAwait(false));

        var upper1 = id1.ToString("U", CultureInfo.InvariantCulture);
        var upper2 = id2.ToString("U", CultureInfo.InvariantCulture);
        var plainUlid = Ulid.New();
        var plainUpper = plainUlid.ToString("U", CultureInfo.InvariantCulture);
        var plainLower = plainUlid.ToString();

        await db.ExecuteAsync(SqlQuery.Raw("create table plain_codes (code text primary key not null);"), token).ConfigureAwait(false);
        await db.ExecuteAsync($"insert into plain_codes (code) values ({plainUpper})", token).ConfigureAwait(false);

        var services = new ServiceCollection();
        services.AddSingleton<IDatabaseRuleChecker>(checker);
        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            using var scope = ValidationSetup.UseServices(provider);

            var validInput = new UlidRuleInput(upper1, upper1, upper1, [upper1, upper2], [upper1, upper2], plainUpper, upper1);
            var validator = UlidRuleValidator.Create(upper1);
            var valid = await ((IValidator<UlidRuleInput>)validator).ValidateAsync(validInput, token).ConfigureAwait(false);
            Assert.True(valid.IsValid, string.Join("; ", valid.Errors.Select(static e => e.ErrorMessage)));

            // Unique must reject uppercase duplicate in both rule orders, and plain text without active ulid rule must stay case-sensitive
            var dupValidator = new UlidDuplicateValidator();
            var dupResult = await ((IValidator<UlidDuplicateInput>)dupValidator).ValidateAsync(
                new UlidDuplicateInput(upper1, upper1, plainLower, plainLower), token).ConfigureAwait(false);
            var failedFields = dupResult.Errors.Select(static e => Str.Snake(e.PropertyName)).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("ulid_then_unique", failedFields);
            Assert.Contains("unique_then_ulid", failedFields);
            Assert.Contains("plain_code", failedFields);
            Assert.Contains("inactive_when_plain_code", failedFields);
        }
    }

    private sealed record UlidRuleInput(
        string UlidThenExists,
        string ExistsThenUlid,
        string UniqueIgnored,
        string[] Ids,
        string[] IdsReversed,
        string PlainCode,
        string WhenUlidThenExists);

    private sealed class UlidRuleValidator : Validator<UlidRuleInput>
    {
        private static readonly AsyncLocal<string?> PendingIgnore = new();
        private readonly string ignoreUpperId = PendingIgnore.Value ?? Ulid.Empty.ToString();

        public UlidRuleValidator()
        {
        }

        internal static UlidRuleValidator Create(string ignoreUpperId)
        {
            PendingIgnore.Value = ignoreUpperId;
            try
            {
                return new UlidRuleValidator();
            }
            finally
            {
                PendingIgnore.Value = null;
            }
        }

        protected override void Rules(RuleBuilder<UlidRuleInput> rules) =>
            rules.Field(x => x.UlidThenExists, "ulid|exists:ulid_items,id")
                .Field(x => x.ExistsThenUlid, "exists:ulid_items,id|ulid")
                .Field(x => x.UniqueIgnored, [Rule.Ulid(), Rule.Unique("ulid_items", "id").Ignore(ignoreUpperId)])
                .Each(x => x.Ids, "ulid|exists:ulid_items,id")
                .Each(x => x.IdsReversed, "exists:ulid_items,id|ulid")
                .Field(x => x.PlainCode, "exists:plain_codes,code")
                .Field(x => x.WhenUlidThenExists, [Rule.When(static () => true, [Rule.Ulid()]), Rule.Exists("ulid_items", "id")]);
    }

    private sealed record UlidDuplicateInput(string UlidThenUnique, string UniqueThenUlid, string PlainCode, string InactiveWhenPlainCode);

    private sealed class UlidDuplicateValidator : Validator<UlidDuplicateInput>
    {
        protected override void Rules(RuleBuilder<UlidDuplicateInput> rules)
        {
            rules.Field(x => x.UlidThenUnique, [Rule.Ulid(), Rule.Unique("ulid_items", "id")]);
            rules.Field(x => x.UniqueThenUlid, [Rule.Unique("ulid_items", "id"), Rule.Ulid()]);
            rules.Field(x => x.PlainCode, [Rule.Exists("plain_codes", "code")]);
            rules.Field(x => x.InactiveWhenPlainCode, [Rule.When(static () => false, [Rule.Ulid()]), Rule.Exists("plain_codes", "code")]);
        }
    }
}
