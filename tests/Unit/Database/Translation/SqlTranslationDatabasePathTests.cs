using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

public sealed class SqlTranslationDatabasePathTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("larasharp-database-path-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task TranslatesTheTenantFolderApartFromTheCentralFolder()
    {
        Write("database/migrations/pgsql/1_central.sql", "create table items (id bigint primary key, central_only boolean not null);");
        Write("database/tenant/migrations/pgsql/1_tenant.sql", "create table items (id bigint primary key, tenant_only text not null);");
        Write("database/tenant/queries/pgsql/find.sql", "select tenant_only from items where id = @id;");
        Write("database/tenant/migrations/sqlite/0_old.sql", "-- handwritten\ncreate table old (id integer primary key);");

        Assert.Equal(1, (await RunAsync("database/tenant", "--check")).Code);
        Assert.Equal(0, (await RunAsync("database/tenant")).Code);

        const string source = "-- Source: database/tenant/";
        Assert.Contains(source + "migrations/pgsql/1_tenant.sql", Read("database/tenant/migrations/sqlite/1_tenant.sql"), StringComparison.Ordinal);
        Assert.Contains(source + "queries/pgsql/find.sql", Read("database/tenant/queries/sqlite/find.sql"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(root, "database/migrations/sqlite")));
        Assert.Equal(0, (await RunAsync("database/tenant/", "--check")).Code);

        Assert.Equal(0, (await RunAsync("database")).Code);
        Assert.Contains("central_only", Read("database/migrations/sqlite/1_central.sql"), StringComparison.Ordinal);

        File.Delete(Path.Combine(root, "database/tenant/queries/pgsql/find.sql"));
        var (_, output, _) = await RunAsync("database/tenant");
        Assert.Contains("Deleted: database/tenant/queries/sqlite/find.sql", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MessagesNameTheTenantFolder()
    {
        var (missing, _, missingError) = await RunAsync("database/tenant");
        Assert.Equal(1, missing);
        Assert.Contains("'database/tenant/migrations/pgsql' or 'database/tenant/queries/pgsql'", missingError, StringComparison.Ordinal);

        Write("database/tenant/migrations/pgsql/1_items.sql", "create table items (id bigint primary key, name text not null);");
        Write("database/tenant/migrations/pgsql/2_change.sql", "create index items_name on items (name);");
        Write("database/tenant/migrations/sqlite/2_change.sql", "PRAGMA writable_schema = 1;");
        Write("database/tenant/migrations/pgsql/3_rebuild.sql", "alter table items alter column name type varchar(20);");

        var (refused, _, error) = await RunAsync("database/tenant");
        Assert.Equal(1, refused);
        Assert.Contains("database/tenant/migrations/sqlite/2_change.sql", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("/srv/database")]
    [InlineData("../database")]
    [InlineData("database//tenant")]
    [InlineData("./database")]
    public async Task RefusesAFolderThatIsNotBelowTheBasePath(string databasePath)
    {
        var (code, _, error) = await RunAsync(databasePath);

        Assert.Equal(1, code);
        Assert.StartsWith("Error: ", error, StringComparison.Ordinal);
    }

    private async Task<(int Code, string Output, string Error)> RunAsync(string databasePath, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await SqlTranslation.RunAsync(args, options =>
        {
            options.BasePath = root;
            options.DatabasePath = databasePath;
            options.AddTarget(new SqliteTranslationTarget());
        }, output, error).ConfigureAwait(false);
        return (code, output.ToString(), error.ToString());
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(root, path));

    private void Write(string path, string content)
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content + "\n");
    }
}
