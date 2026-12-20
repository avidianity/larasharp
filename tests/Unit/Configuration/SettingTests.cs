using Larasharp.Framework.Configuration;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class SettingTests
{
    [Fact(DisplayName = "Larasharp.Tests.Unit.CoreTests.TypedSettingsRejectUnknownVariants")]
    public void TypedSettingsRejectUnknownVariants()
    {
        var setting = new Setting<string>("theme", "light", ["light", "dark"]);
        Assert.Equal("light", setting.DefaultValue);
        Assert.Equal("dark", setting.Validate("dark"));
        Assert.Throws<ArgumentOutOfRangeException>(() => setting.Validate("other"));
    }
}
