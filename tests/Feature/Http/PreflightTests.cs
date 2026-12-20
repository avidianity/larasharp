using Larasharp.Framework.Http.Middleware;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class PreflightTests
{
    [Fact]
    public void RequiredKeysIncludesNotNullValidator()
    {
        Assert.Contains("http-validation.NotNullValidator", Preflight.RequiredKeys);
    }
}
