using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class StorageOptionsTests
{
    [Fact]
    public void DuplicateRegistrationChecksFormatOnce()
    {
        var services = new ServiceCollection().AddSingleton(new SettingsStore(new Dictionary<string, string>()));
        var calls = 0;
        for (var i = 0; i < 2; i++)
            services.AddSettings<StorageOptions>(_ => calls++);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("https://example.test/path?token=private")]
    [InlineData("https://example.test/path#private")]
    [InlineData("https://user:private@example.test/path")]
    [InlineData("/path?token=private")]
    [InlineData("//example.test/path#private")]
    [InlineData("mailto:team?token=private")]
    public void RepositoryMasksSensitiveUrls(string address)
    {
        var repository = new ConfigRepository(new Dictionary<string, object?>
        {
            ["OTHER_URL"] = address,
            ["PUBLIC_URL"] = "https://example.test/path",
            ["APP_NAME"] = "Support: FAQ #2",
            ["services.cdn"] = new Dictionary<string, object?> { ["url"] = address },
        });
        var masked = repository.Masked();
        Assert.Equal("***", masked["OTHER_URL"]);
        Assert.Equal("https://example.test/path", masked["PUBLIC_URL"]);
        Assert.Equal("Support: FAQ #2", masked["APP_NAME"]);
        Assert.DoesNotContain(masked.Values, value => value.Contains("private", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("production")]
    [InlineData("staging")]
    public void GeneratedKeyCannotSignOutsideDevelopment(string environment)
    {
        var settings = new SettingsStore(new Dictionary<string, string>
        {
            ["FILESYSTEM_KEY"] = "change-me",
            ["FILESYSTEM_URL"] = "https://example.test/files/",
            ["FILESYSTEM_DISK"] = "local",
        });
        var storage = settings.Get<StorageOptions>();
        using var services = new ServiceCollection().AddSingleton(new AppOptions("Test", environment)).BuildServiceProvider();
        Assert.True(storage.FileKeyGenerated);
        Assert.Equal("FILESYSTEM_KEY", Assert.Throws<InvalidDataException>(() => storage.Check(services)).Message);
        settings.Change<StorageOptions>((current, _) => current with { FileKey = new Secret(new string('a', 64)) });
        Assert.False(settings.Get<StorageOptions>().FileKeyGenerated);
    }

    [Fact]
    public void DriverChecksItsOwnSettingsAfterOverrides()
    {
        var settings = new SettingsStore(new Dictionary<string, string>());
        var storage = settings.Get<StorageOptions>();
        var services = new ServiceCollection().AddSingleton(settings);
        new FilesystemServiceProvider().Register(services);
        services.AddSettings<ArchiveSettings>();
        services.AddKeyedSingleton<IFilesystemDriver, MemoryStorage>("archive");
        using var provider = services.BuildServiceProvider();
        Assert.Equal("FILESYSTEM_URL is required.", Assert.Throws<InvalidDataException>(() => storage.Check(provider)).Message);
        storage = storage with { Origin = new Uri("https://files.test/") };
        Assert.Equal("FILESYSTEM_KEY is required.", Assert.Throws<InvalidDataException>(() => storage.Check(provider)).Message);
        storage = storage with { FileKey = new Secret(new string('b', 64)) };
        Assert.Equal("FILESYSTEM_DISK is required.", Assert.Throws<InvalidDataException>(() => storage.Check(provider)).Message);
        settings.Change<StorageOptions>((_, _) => storage with { Disk = "archive" });
        provider.GetRequiredService<StorageOptions>().Check(provider);
        Assert.Equal("ARCHIVE_KEY is required.", Assert.Throws<InvalidDataException>(() =>
            provider.GetRequiredService<ArchiveSettings>().Check(provider)).Message);
    }

    [Fact]
    public void SelectedAzureRequiresContainerAndAcceptsFinalSettings()
    {
        var settings = new SettingsStore(new Dictionary<string, string> { ["AZURE_STORAGE_CONNECTION"] = "private" });
        using var services = new ServiceCollection().AddSingleton(new StorageOptions("azure")).BuildServiceProvider();
        var azure = settings.Get<AzureStorageOptions>();
        Assert.Equal("AZURE_STORAGE_CONTAINER is required.", Assert.Throws<InvalidDataException>(() => azure.Check(services)).Message);
        settings.Change<AzureStorageOptions>((options, _) => options with { Container = "uploads" });
        settings.Get<AzureStorageOptions>().Check(services);
    }

    private sealed record ArchiveSettings(Secret? Key) : ISettings<ArchiveSettings>
    {
        public static string Section => "filesystem.archive";

        public static ArchiveSettings Read(Env env) => new(env.OptionalSecret("ARCHIVE_KEY"));

        public void Check(IServiceProvider services)
        {
            if (services.GetRequiredService<StorageOptions>().Disk == "archive" && Key is null)
                throw SettingsError.Missing("ARCHIVE_KEY");
        }
    }
}
