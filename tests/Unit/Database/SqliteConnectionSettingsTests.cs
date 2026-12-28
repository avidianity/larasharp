using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqliteConnectionSettingsTests
{
    [Fact]
    public void OldDirectorySettingNamesItsReplacement()
    {
        var env = new Env(new Dictionary<string, string> { ["TENANCY_SQLITE_DIR"] = "storage/tenants" });
        var error = Assert.Throws<InvalidDataException>(() => SqliteSettings.Read(env));
        Assert.Equal("TENANCY_SQLITE_DIR is now DB_SQLITE_DIR.", SettingsError.Describe(error, "is not valid."));
    }

    [Fact]
    public void ANamedMemoryDatabaseNeverUsesAFile()
    {
        var settings = Resolve("Data Source=scratch;Mode=Memory");
        Assert.Null(settings.FilePath);
        Assert.Null(settings.CreateConnectionString);
        Assert.Equal(":memory:", settings.DisplayName);
        Assert.False(settings.RequireExistingFile);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheConnectionStringDecidesAboutForeignKeys(bool enabled)
    {
        Assert.Equal(enabled, Resolve($"Data Source=app.sqlite;Foreign Keys={enabled}").ForeignKeys);
        Assert.Equal(enabled, Resolve($"Data Source=:memory:;Foreign Keys={enabled}").ForeignKeys);
    }

    private static SqliteConnectionSettings Resolve(string connectionString) =>
        SqliteConnectionSettings.Resolve(SqliteConnectionOptions.FromConnectionString("default", connectionString));
}
