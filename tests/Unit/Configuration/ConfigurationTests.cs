using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Logging;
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
        Assert.Equal("/private/downloads/", ApplicationOptions.Load(fixture.PathName).Settings.Get<StorageOptions>().FileOrigin.AbsolutePath);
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
        var error = Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName).Settings.Get<LogOptions>());
        Assert.Equal($"{key} must be one of: Emergency, Alert, Critical, Error, Warning, Notice, Info, Debug.", error.Message);
    }

    [Fact(DisplayName = "LS-004__configuration")]
    public void ConfigurationFailsClosed()
    {
        using var fixture = new Fixture();
        var path = fixture.PathName;
        var postgres = fixture.Config.Settings.Get<PostgresSettings>();
        Assert.Equal("***", fixture.Config.Display["DB_PASSWORD"]);
        Assert.Equal("change-me", postgres.Password.Reveal());
        var invalid = File.ReadAllText(path).Replace("DB_PORT=5432", "DB_PORT=0", StringComparison.Ordinal);
        File.WriteAllText(path, invalid);
        var invalidOptions = ApplicationOptions.Load(path);
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(invalidOptions).Register(services);
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        Assert.Contains("DB_PORT", Assert.Throws<InvalidDataException>(() => invalidOptions.Settings.Get<PostgresSettings>().Check(provider)).Message, StringComparison.Ordinal);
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
    [InlineData("FILESYSTEM_URL=http://example.test/files/", "FILESYSTEM_URL")]
    [InlineData("FILESYSTEM_URL=https://example.test/files", "FILESYSTEM_URL")]
    [InlineData("FILESYSTEM_KEY=short", "FILESYSTEM_KEY")]
    public void RejectsInvalidFilesystemSettings(string setting, string expectedKey) =>
        OptionValidationTests.AssertSettingsError<StorageOptions>(setting, expectedKey);

    [Theory]
    [InlineData("LOG_STACK=daily,daily", "LOG_STACK must be a list of distinct channel names without 'stack'.")]
    [InlineData("LOG_STACK=daily,stack", "LOG_STACK must be a list of distinct channel names without 'stack'.")]
    [InlineData("LOG_SLACK_WEBHOOK_URL=http://hooks.slack.com/services/team/channel/example", "LOG_SLACK_WEBHOOK_URL must be a valid Slack incoming webhook URL.")]
    public void RejectsInvalidLogStackAndNonHttpsSlackWebhook(string setting, string expectedMessage) =>
        OptionValidationTests.AssertSettingsError<LogOptions>(setting, expectedMessage);
}
