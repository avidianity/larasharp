using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Validation;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class PreflightTests
{
    [Fact]
    public void RequiredKeysIncludesNotNullValidator()
    {
        var services = new ServiceCollection();
        new ValidationServiceProvider(typeof(PreflightTests).Assembly).Register(services);
        using var provider = services.BuildServiceProvider();
        var keys = Preflight.RequiredKeys
            .Concat(provider.GetServices<IPreflightCheck>().SelectMany(check => check.RequiredKeys));
        Assert.Contains("http-validation.NotNullValidator", keys);
    }
}
