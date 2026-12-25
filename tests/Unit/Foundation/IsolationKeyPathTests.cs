using Larasharp.Framework.Foundation;
using Xunit;

namespace Larasharp.Tests.Unit.Foundation;

public sealed class IsolationKeyPathTests
{
    [Theory]
    [InlineData("tenant 1")]
    [InlineData("münchen/∆")]
    public void PathOfAScopeNamesIt(string scope) =>
        Assert.Equal(scope, IsolationKey.ScopeOfPath(IsolationKey.PathPrefix(scope) + "/folder/a.txt"));

    [Theory]
    [InlineData("a.txt")]
    [InlineData("~iso/YWE")]
    [InlineData("~iso/YWE/")]
    [InlineData("~iso//a.txt")]
    [InlineData("~iso/IA/a.txt")]
    [InlineData("~iso/YW/a.txt/not-canonical")]
    [InlineData("~iso/_w/a.txt")]
    [InlineData("~iso/~iso/YWE/a.txt")]
    [InlineData("other/YWE/a.txt")]
    public void EveryOtherPathNamesNoScope(string path) => Assert.Null(IsolationKey.ScopeOfPath(path));
}
