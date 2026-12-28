using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class DisplayCopyTests
{
    private sealed record First : ISettings<First>
    {
        public static string Section => "first";
        public static First Read(Env env) => new();
    }

    private sealed record Second(string? Value) : ISettings<Second>
    {
        public static string Section => "second";
        public static Second Read(Env env) => new(env.OptionalString("ALT"));
    }

    private static SettingsStore Original()
    {
        var store = new SettingsStore(new Dictionary<string, string>(StringComparer.Ordinal) { ["ALT"] = "abc", ["EXTRA"] = "value" });
        store.Get<First>();
        store.Get<Second>();
        store.Freeze();
        return store;
    }

    private static SettingsStore ReadOnCopy(SettingsStore store, Action<Env> read)
    {
        var copy = store.ForDisplay(null);
        copy.Change<First>((value, env) =>
        {
            read(env);
            return value;
        });
        return copy;
    }

    [Fact]
    public void CopyMasksEarlierReadsAcrossSections()
    {
        var store = Original();
        var copy = ReadOnCopy(store, static env => env.Secret("ALT"));
        Assert.Equal("***", copy.Display["ALT"]);
        Assert.Equal("***", copy.SectionDisplay("second")!["ALT"]);
        Assert.Equal("abc", store.Display["ALT"]);
    }

    [Fact]
    public void ReadsOnTheCopyNeverReachTheFrozenStore()
    {
        var store = Original();
        var copy = ReadOnCopy(store, static env => env.OptionalString("EXTRA"));
        Assert.Equal("value", copy.Display["EXTRA"]);
        Assert.DoesNotContain("EXTRA", store.Display.Keys);
    }

    [Fact]
    public void ExcludedSectionsDoNotSurviveTheCopy()
    {
        var copy = Original().ForDisplay(null, "first");
        Assert.Null(copy.SectionDisplay("second"));
        Assert.DoesNotContain("ALT", copy.Display.Keys);
    }

    [Fact]
    public void ReadingAnExcludedSectionLaterKeepsItHidden()
    {
        var copy = Original().ForDisplay(null, "first");
        copy.Get<Second>();
        Assert.Null(copy.SectionDisplay("second"));
        Assert.DoesNotContain("ALT", copy.Display.Keys);
    }

    [Fact]
    public void EarlierSecretsStayMaskedInTheCopy()
    {
        var store = Original();
        store.CreateEnv().Secret("ALT");
        Assert.DoesNotContain("ALT", store.ForDisplay(null, "first").Display.Keys);
        var copy = store.ForDisplay(null, "second");
        Assert.Equal("***", copy.SectionDisplay("second")!["ALT"]);
    }
}
