using Larasharp.Framework.Authorization;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit;

public sealed class CoreTests
{
    [Fact]
    public void CurrencyAndSecrets()
    {
        var price = new Money(1.05m, "USD");
        Assert.Equal(2.10m, (price + price).Amount);
        Assert.Throws<InvalidOperationException>(() => price - new Money(2, "EUR"));
        Assert.Equal("***", $"{new Secret("private")}");
    }

    [Fact]
    public void MidnightAndIds()
    {
        using var fixture = new Fixture();
        var clock = fixture.Clock;
        Assert.Equal(TimeSpan.Zero, clock.Now().Offset);
        Assert.Equal(new DateOnly(2031, 2, 2), clock.Today());
        clock.Advance(TimeSpan.FromSeconds(1));
        var date = clock.Today().ToString("O", CultureInfo.InvariantCulture);
        Assert.Equal(new DateOnly(2031, 2, 3), DateOnly.ParseExact(date, "O", CultureInfo.InvariantCulture));
        var id = clock.NewId<Actor>();
        Assert.Equal(7, id.Value.Version);
        Assert.NotEqual(id, clock.NewId<Actor>());
        Assert.Throws<ArgumentException>(() => new EntityId<Actor>(Guid.Empty));
        Assert.NotEqual(typeof(LegacyId<Actor>), typeof(LegacyId<SystemActor>));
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

    [Fact(DisplayName = "LS-005__authorization")]
    public async Task AuthorizationRequiresAnIdentityGrantAndMatchingResource()
    {
        var policy = new Permissions();
        Assert.Throws<ArgumentNullException>(() => new Access(null!, policy, ["read"]));
        var access = new Access(new Actor("caller"), policy, ["read", "write"]);
        var token = TestContext.Current.CancellationToken;
        await access.DemandAsync("read", "caller", policy, token);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.DemandAsync("write", "caller", policy, token).AsTask());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.DemandAsync("read", "other", policy, token).AsTask());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => access.DemandAsync("unknown", "caller", policy, token).AsTask());
    }

    [Fact]
    public void TypedSettingsRejectUnknownVariants()
    {
        var setting = new Setting<string>("theme", "light", ["light", "dark"]);
        Assert.Equal("light", setting.DefaultValue);
        Assert.Equal("dark", setting.Validate("dark"));
        Assert.Throws<ArgumentOutOfRangeException>(() => setting.Validate("other"));
    }

    private sealed class Permissions : IGrants, IPolicy<string>
    {
        public bool Allows(AccessActor actor, string resource) => actor.Name == resource;

        public ValueTask<bool> AllowsAsync(AccessActor actor, string permission, CancellationToken cancellationToken)
            => ValueTask.FromResult(permission != "write");
    }
}
