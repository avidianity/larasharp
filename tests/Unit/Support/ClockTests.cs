using Larasharp.Framework.Authorization;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed class ClockTests
{
    [Fact(DisplayName = "Larasharp.Tests.Unit.CoreTests.MidnightAndIds")]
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
}
