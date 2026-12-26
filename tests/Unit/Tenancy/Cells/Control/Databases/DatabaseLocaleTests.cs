using Larasharp.Framework.Tenancy.Databases;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Databases;

public sealed class DatabaseLocaleTests
{
    [Theory]
    [InlineData("UTF8|c|en_US.utf8|C||", "encoding E'UTF8' lc_collate E'en_US.utf8' lc_ctype E'C' locale_provider libc")]
    [InlineData("UTF8|b|C|C|C.UTF-8|", "encoding E'UTF8' lc_collate E'C' lc_ctype E'C' locale_provider builtin builtin_locale E'C.UTF-8'")]
    [InlineData("UTF8|i|C|C|de|", "encoding E'UTF8' lc_collate E'C' lc_ctype E'C' locale_provider icu icu_locale E'de'")]
    [InlineData("UTF8|i|C|C|de|& a < b | c", "encoding E'UTF8' lc_collate E'C' lc_ctype E'C' locale_provider icu icu_locale E'de' icu_rules E'& a < b | c'")]
    public void EachProviderHasItsOwnOptions(string locale, string expected) => Assert.Equal(expected, DatabaseLocale.Write(locale));

    [Fact]
    public void TheOperatingSystemNeedsBothNames() =>
        Assert.Equal(["de_DE.UTF-8", "C"], DatabaseLocale.SystemNamesOf("UTF8|i|de_DE.UTF-8|C|de|"));
}
