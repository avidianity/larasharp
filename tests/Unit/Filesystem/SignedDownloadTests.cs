using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Tests.Support.Core;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class SignedDownloadTests
{
    [Theory]
    [InlineData("https://example.org/app/files/", "/app", "hello")]
    [InlineData("https://example.org/disk%20name%231%25v/files/", "/disk name#1%v", "escaped-ok")]
    public async Task DownloadSupportsPathBaseAndEscapedCharacters(string origin, string pathBase, string payload)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new Fixture();
        var updated = (await File.ReadAllTextAsync(fixture.PathName, token))
            .Replace("FILESYSTEM_URL=https://localhost/files/", "FILESYSTEM_URL=" + origin, StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, updated, token);
        var options = ApplicationOptions.Load(fixture.PathName).Settings.Get<StorageOptions>();
        var disk = new StorageDisk(new MemoryStorage(), options.FileOrigin, new byte[32], () => DateTimeOffset.UnixEpoch);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        await disk.PutAsync("docs/report.txt", content, Visibility.Private, token);
        var url = disk.TemporaryUrl("docs/report.txt", TimeSpan.FromMinutes(5));

        var context = new DefaultHttpContext();
        context.Request.PathBase = pathBase;
        context.Request.Path = "/files/docs/report.txt";
        context.Request.QueryString = new QueryString(url.Query);
        using var body = new MemoryStream();
        context.Response.Body = body;

        await SignedDownload.DownloadAsync(context, disk, options);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(payload, Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task DownloadReturnsNotFoundForInvalidPath()
    {
        using var fixture = new Fixture();
        var disk = new StorageDisk(new MemoryStorage(), fixture.Config.Settings.Get<StorageOptions>().FileOrigin, new byte[32], () => DateTimeOffset.UnixEpoch);
        var context = new DefaultHttpContext();
        context.Request.Path = "/files/bad%20name";
        using var body = new MemoryStream();
        context.Response.Body = body;

        await SignedDownload.DownloadAsync(context, disk, fixture.Config.Settings.Get<StorageOptions>());

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }
}
