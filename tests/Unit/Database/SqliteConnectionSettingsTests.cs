using Larasharp.Framework.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqliteConnectionSettingsTests
{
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
