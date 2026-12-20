using Larasharp.Framework.Http;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class MessageCatalogTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("larasharp-lang-");

    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public void LoadsEmbeddedDefaultsWhenLanguageDirectoryIsAbsent()
    {
        var catalog = MessageCatalog.Load(root.FullName);

        Assert.NotEmpty(catalog.Get("http.not_found"));
        Assert.NotEmpty(catalog.Get("http-validation.NotNullValidator"));
        Assert.Contains("http.not_found", catalog.Keys);
        Assert.Throws<KeyNotFoundException>(() => catalog.Get("http.does_not_exist"));
        Assert.Throws<KeyNotFoundException>(() => catalog.Require(["http.not_found", "http.missing"]));
    }

    [Fact]
    public async Task OverlaysDiskFilesOnTopOfEmbeddedDefaultsAndRejectsNullJson()
    {
        var lang = Directory.CreateDirectory(Path.Combine(root.FullName, "lang", "en"));
        await File.WriteAllTextAsync(
            Path.Combine(lang.FullName, "http.json"),
            """{"not_found": "Custom missing", "custom_key": "Hello {name}"}""",
            TestContext.Current.CancellationToken);

        var catalog = MessageCatalog.Load(root.FullName);
        Assert.Equal("Custom missing", catalog.Get("http.not_found"));
        Assert.Equal("Hello Alice", catalog.Format("http.custom_key", ("name", "Alice")));
        Assert.NotEmpty(catalog.Get("http-validation.NotNullValidator"));

        await File.WriteAllTextAsync(
            Path.Combine(lang.FullName, "broken.json"),
            "null",
            TestContext.Current.CancellationToken);
        Assert.Throws<InvalidDataException>(() => MessageCatalog.Load(root.FullName));
    }
}
