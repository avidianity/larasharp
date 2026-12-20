using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class ConfigurationTests
{
    [Fact]
    public void AcceptsCustomHttpsDownloadDirectory()
    {
        using var fixture = new Fixture();
        var content = File.ReadAllText(fixture.PathName);
        File.WriteAllText(fixture.PathName, content.Replace("/files/", "/private/downloads/", StringComparison.Ordinal));
        Assert.Equal("/private/downloads/", ApplicationOptions.Load(fixture.PathName).FileOrigin.AbsolutePath);
    }

    [Theory]
    [InlineData("LOG_LEVEL", "-1")]
    [InlineData("LOG_DAILY_LEVEL", "8")]
    [InlineData("LOG_SINGLE_LEVEL", "3")]
    [InlineData("LOG_STACK_LEVEL", "Error,Warning")]
    public void RequiresNamedLogLevels(string key, string level)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\n{key}={level}\n");
        Assert.Equal(key, Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName)).Message);
    }

    [Fact(DisplayName = "LS-004__configuration")]
    public void ConfigurationFailsClosed()
    {
        using var fixture = new Fixture();
        var path = fixture.PathName;
        Assert.Equal("***", fixture.Config.Display["DB_PASSWORD"]);
        Assert.Equal("change-me", fixture.Config.Database.Password.Reveal());
        var invalid = File.ReadAllText(path).Replace("DB_PORT=5432", "DB_PORT=0", StringComparison.Ordinal);
        File.WriteAllText(path, invalid);
        Assert.Equal("DB_PORT", Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(path)).Message);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.OtherRead);
            Assert.Throws<UnauthorizedAccessException>(() => ApplicationOptions.Load(path));
        }
        File.Delete(path);
        Assert.Throws<FileNotFoundException>(() => ApplicationOptions.Load(path));
    }

    [Theory]
    [InlineData("FILESYSTEM_KEY=zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz", "FILESYSTEM_KEY")]
    [InlineData("LOG_STACK=daily,daily", "LOG_STACK")]
    [InlineData("LOG_STACK=daily,stack", "LOG_STACK")]
    [InlineData("LOG_SLACK_WEBHOOK_URL=http://hooks.slack.com/services/team/channel/example", "LOG_SLACK_WEBHOOK_URL")]
    public void RejectsInvalidFilesystemKeyLogStackAndNonHttpsSlackWebhook(string setting, string expectedKey)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\n{setting}\n");
        Assert.Equal(expectedKey, Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName)).Message);
    }
}
