using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class ConfigurationTests
{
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
}
